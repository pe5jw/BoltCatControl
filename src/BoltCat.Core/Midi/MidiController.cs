using System.Text.Json.Serialization;

namespace BoltCat.Core.Midi;

[JsonConverter(typeof(JsonStringEnumConverter<PttMode>))]
public enum PttMode
{
    /// <summary>Zenden zolang de knop ingedrukt is.</summary>
    Hold,
    /// <summary>Druk = zenden, nog eens drukken = ontvangen.</summary>
    Toggle,
}

/// <summary>Wat leren opleverde: de knop (met geraden soort) en de geraden codering.</summary>
public sealed record MidiLearnResult(MidiControl Control, EncoderSettings Coding, IReadOnlyList<int> Values)
{
    public string Text => Control.Type switch
    {
        MidiControlType.Encoder => $"{Control} · {Coding.CodingText} · waarden {string.Join(" ", Values.Take(10))}",
        MidiControlType.Knob    => $"{Control} · waarden {string.Join(" ", Values.Take(10))}",
        _ => Control.ToString(),
    };
}

/// <summary>
/// MIDI → radio, met één lijst koppelingen (zoals BoltSDR):
///   VFO afstemmen: encoder (zones, pulsen per stap, stapfactor, throttle) of draaiknop/schuif
///   PTT          : vasthouden of aan/uit
///   overige acties: knop indrukken; encoder/draaiknop = rechtsom de actie, linksom de tegenhanger
/// Leren: klik op Leer bij een actie en beweeg de knop; daarna opent Bewerk met de gevonden knop.
/// </summary>
public sealed class MidiController : IDisposable
{
    private readonly RigController _rig;
    private readonly Func<int> _stepHz;
    private readonly object _lock = new();
    private IMidiInput? _input;
    private MidiSettings _settings = new();

    // Leren
    private MidiAction? _learnFor;
    private bool _learning;
    private MidiControl? _learnControl;
    private readonly List<int> _learnValues = [];
    private bool _learnReleased;
    private Timer? _learnTimer;
    private long _learnStarted, _learnFirst;

    // Draaiknop/schuif (absoluut): vorige waarde per knop
    private readonly Dictionary<(int, int), int> _knobLast = [];
    // Pulsen per stap: opgetelde pulsen per knop
    private readonly Dictionary<(int, int), int> _pulses = [];
    // Throttle voor de VFO: nog te versturen Hz
    private long _pendingHz;
    private bool _throttleArmed;
    private Timer? _throttle;
    // Laatste bericht van de VFO-encoder: zijn tweede CC (encoders die er twee sturen) is dan geen knop
    private long _lastTuneTick;

    public MidiController(RigController rig, Func<int> stepHz)
    {
        _rig = rig;
        _stepHz = stepHz;
    }

    public MidiSettings Settings => _settings;
    public string? OpenDevice => _input?.Name;
    public bool IsOpen => _input is not null;
    public bool IsLearning => _learning;

    /// <summary>Elk binnenkomend bericht (voor de monitor en de MIDI LED). Achtergrondthread.</summary>
    public event Action<MidiMessage>? MessageReceived;
    public event Action<string>? Notice;

    /// <summary>Een knop met een actie (band, mode, stap, ...). Achtergrondthread.</summary>
    public event Action<MidiAction>? ActionTriggered;

    /// <summary>Voortgang van het leren.</summary>
    public event Action<string>? LearnProgress;

    /// <summary>Leren klaar: voor welke actie, wat er gevonden is (null = niets/geannuleerd) en uitleg.</summary>
    public event Action<MidiAction?, MidiLearnResult?, string>? Learned;

    // ── Instellingen / apparaat ───────────────────────────────────────────

    /// <summary>Instellingen toepassen en het apparaat (her)openen. Geeft een foutmelding terug of null.</summary>
    public string? Apply(MidiSettings settings)
    {
        _settings = settings.Clone();
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.Device))
        {
            Close();
            return null;
        }
        if (_input?.Name == settings.Device) return null;
        try
        {
            Attach(MidiDevices.Open(settings.Device));
            Notice?.Invoke($"MIDI: {settings.Device}");
            return null;
        }
        catch (Exception ex)
        {
            Close();
            Notice?.Invoke($"MIDI: {ex.Message}");
            return ex.Message;
        }
    }

    /// <summary>Een ingang koppelen (ook voor tests met een nep-ingang).</summary>
    public void Attach(IMidiInput input)
    {
        Close();
        _input = input;
        input.Received += OnMessage;
    }

    public void Close()
    {
        var input = _input;
        _input = null;
        if (input is null) return;
        input.Received -= OnMessage;
        try { input.Dispose(); } catch { }
    }

    public void Dispose()
    {
        CancelLearn();
        Close();
        _throttle?.Dispose();
    }

    // ── Berichten ─────────────────────────────────────────────────────────

    private void OnMessage(MidiMessage m)
    {
        MessageReceived?.Invoke(m);
        if (m.Kind == MidiKind.Other) return;

        var s = _settings;
        if (s.MappingFor(MidiAction.Tune) is { } tune && tune.Control.Matches(m)) _lastTuneTick = Environment.TickCount64;

        if (_learning)
        {
            Learn(m);
            return;
        }

        var map = s.Mappings.FirstOrDefault(x => x.Control.Matches(m));
        if (map is not null) Execute(map, m);
    }

    private void Execute(MidiMapping map, MidiMessage m)
    {
        var c = map.Control;
        bool cc = m.Kind == MidiKind.ControlChange;

        if (c.Type == MidiControlType.Button || !cc)
        {
            if (map.Action == MidiAction.Ptt)
            {
                if (map.Toggle)
                {
                    if (m.IsPress) _ = _rig.SetPttAsync(!_rig.State.Ptt);
                }
                else if (m.IsPress) _ = _rig.SetPttAsync(true);
                else if (m.IsRelease) _ = _rig.SetPttAsync(false);
                return;
            }
            if (m.IsPress) ActionTriggered?.Invoke(map.Action);
            return;
        }

        int steps = c.Type == MidiControlType.Knob
            ? KnobDelta(c, m.Value) * (map.Encoder.Invert ? -1 : 1)
            : EncoderSteps(map, m.Value);
        if (steps == 0) return;

        switch (map.Action)
        {
            case MidiAction.Tune:
                Tune((long)Math.Round(steps * (double)_stepHz() * map.StepFactor / 1000.0), map.ThrottleMs);
                break;
            case MidiAction.Ptt:
                break; // PTT op een draaiknop: niets
            default:
                Turn(map.Action, steps);
                break;
        }
    }

    /// <summary>
    /// Encoder: afwijking van het midden → richting × vermenigvuldiger uit de zones (zonder zones:
    /// de afwijking zelf). Bij vermenigvuldiger 1 tellen de pulsen op tot <see cref="MidiMapping.PulsesPerStep"/>.
    /// </summary>
    private int EncoderSteps(MidiMapping map, int value)
    {
        var enc = map.Encoder;
        int raw = enc.Raw(value);
        if (raw == 0) return 0;
        int dir = Math.Sign(raw) * (enc.Invert ? -1 : 1);
        int dist = Math.Abs(raw);
        int mult = enc.Zones is { Count: > 0 } zones
            ? (zones.OrderBy(z => z.UpTo).FirstOrDefault(z => dist <= z.UpTo) ?? zones.MaxBy(z => z.UpTo)!).Steps
            : dist;
        if (mult <= 0) return 0;

        var key = (map.Control.Channel, map.Control.Number);
        lock (_pulses)
        {
            if (mult > 1 || map.PulsesPerStep <= 1)
            {
                _pulses[key] = 0;
                return dir * mult;
            }
            int acc = _pulses.TryGetValue(key, out var a) && Math.Sign(a) == dir ? a : 0;
            acc += dir;
            if (Math.Abs(acc) < map.PulsesPerStep)
            {
                _pulses[key] = acc;
                return 0;
            }
            _pulses[key] = 0;
            return dir;
        }
    }

    /// <summary>VFO afstemmen; met throttle worden stappen kort verzameld en samen verstuurd.</summary>
    private void Tune(long hz, int throttleMs)
    {
        if (hz == 0) return;
        if (throttleMs <= 0)
        {
            _rig.TuneBy(hz);
            return;
        }
        lock (_lock)
        {
            _pendingHz += hz;
            _throttle ??= new Timer(_ => FlushTune(), null, Timeout.Infinite, Timeout.Infinite);
            if (!_throttleArmed)
            {
                _throttleArmed = true;
                _throttle.Change(throttleMs, Timeout.Infinite);
            }
        }
    }

    private void FlushTune()
    {
        long hz;
        lock (_lock)
        {
            hz = _pendingHz;
            _pendingHz = 0;
            _throttleArmed = false;
        }
        if (hz != 0) _rig.TuneBy(hz);
    }

    /// <summary>Alles wat nog in de throttle zit nu versturen (tests, afsluiten).</summary>
    public void FlushPending() => FlushTune();

    /// <summary>
    /// Encoder of draaiknop op een actie: rechtsom = de actie, linksom = de tegenhanger
    /// (omhoog ↔ omlaag). Acties zonder tegenhanger alleen rechtsom. Hooguit 5 per bericht.
    /// </summary>
    private void Turn(MidiAction action, int steps)
    {
        var target = steps > 0 ? action : MidiActions.Opposite(action);
        if (target is not { } t) return;
        for (int i = 0; i < Math.Min(Math.Abs(steps), 5); i++) ActionTriggered?.Invoke(t);
    }

    /// <summary>Absolute knop: verschil met de vorige waarde (eerste bericht: 0).</summary>
    private int KnobDelta(MidiControl c, int value)
    {
        lock (_knobLast)
        {
            var key = (c.Channel, c.Number);
            int delta = _knobLast.TryGetValue(key, out var last) ? value - last : 0;
            _knobLast[key] = value;
            return delta;
        }
    }

    // ── Leren ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Leren voor een actie (null = alleen kijken wat er binnenkomt): de eerste knop die je beweegt
    /// wordt gevonden. Daarna nog even luisteren om te zien wat voor knop het is.
    /// </summary>
    public void StartLearn(MidiAction? action)
    {
        lock (_lock)
        {
            if (_input is null)
            {
                Learned?.Invoke(action, null, "Kies eerst een MIDI apparaat.");
                return;
            }
            _learnFor = action;
            _learning = true;
            _learnControl = null;
            _learnValues.Clear();
            _learnReleased = false;
            _learnStarted = Environment.TickCount64;
            _learnFirst = 0;
            _learnTimer?.Dispose();
            _learnTimer = new Timer(_ => LearnTick(), null, 100, 100);
        }
        LearnProgress?.Invoke(action is { } a
            ? $"Leren voor '{MidiActions.Label(a)}': {(MidiActions.DefaultType(a) == MidiControlType.Encoder ? "draai aan de knop…" : "druk op de knop…")}"
            : "Beweeg een knop…");
    }

    public void CancelLearn()
    {
        lock (_lock)
        {
            _learning = false;
            _learnTimer?.Dispose();
            _learnTimer = null;
        }
    }

    /// <summary>
    /// Sommige encoders sturen per klik twee CC's (bijv. CC 64 = 64/66 en CC 65 = 1/127).
    /// Leer je een knop terwijl de VFO-encoder net draait, dan is die tweede CC geen knop.
    /// </summary>
    private bool IsTuneCompanion(MidiMessage m)
    {
        if (_learnFor == MidiAction.Tune || m.Kind != MidiKind.ControlChange) return false;
        if (_settings.MappingFor(MidiAction.Tune) is not { } t || t.Control.Kind != MidiKind.ControlChange || t.Control.Channel != m.Channel)
            return false;
        if (m.Number == t.Control.Number) return Environment.TickCount64 - _lastTuneTick < 400;
        return Math.Abs(m.Number - t.Control.Number) == 1 && Environment.TickCount64 - _lastTuneTick < 400;
    }

    private void Learn(MidiMessage m)
    {
        string? progress = null;
        lock (_lock)
        {
            if (!_learning) return;
            if (_learnControl is null)
            {
                // Begin bij een druk (Note On / CC) — niet bij het loslaten van een vorige knop
                if (m.Kind == MidiKind.NoteOff || (m.Kind == MidiKind.NoteOn && m.Value == 0)) return;
                if (IsTuneCompanion(m)) return;
                _learnControl = MidiControl.From(m);
                _learnFirst = Environment.TickCount64;
            }
            if (!_learnControl.Matches(m)) return; // andere knop: negeren
            if (m.Kind == MidiKind.ControlChange) _learnValues.Add(m.Value);
            if (m.IsRelease) _learnReleased = true;
            var kind = _learnControl.Kind == MidiKind.ControlChange ? "CC" : "Noot";
            progress = $"Gevonden: {kind} {_learnControl.Number} · kanaal {_learnControl.Channel}"
                     + (_learnValues.Count > 0 ? $" · {string.Join(" ", _learnValues.TakeLast(10))}" : "");
        }
        if (progress is not null) LearnProgress?.Invoke(progress);
    }

    /// <summary>Na de eerste melding nog even luisteren (knop loslaten, encoder doordraaien), dan klaar.</summary>
    private void LearnTick()
    {
        MidiLearnResult? result = null;
        MidiAction? action;
        string message;
        lock (_lock)
        {
            if (!_learning) return;
            action = _learnFor;
            var now = Environment.TickCount64;
            if (_learnControl is null)
            {
                if (now - _learnStarted < 20_000) return;
                message = "Niets ontvangen.";
            }
            else
            {
                if (now - _learnFirst < 700) return;
                result = Classify(_learnControl, _learnValues, _learnReleased, action);
                message = result.Text;
            }
            _learning = false;
            _learnTimer?.Dispose();
            _learnTimer = null;
        }
        Learned?.Invoke(action, result, message);
    }

    /// <summary>Wat voor knop is het? Noot = knop; CC: 0/127 = knop, oplopend/aflopend = draaiknop, anders encoder.</summary>
    public static MidiLearnResult Classify(MidiControl control, IReadOnlyList<int> values, bool released, MidiAction? action)
    {
        var expected = action is { } a ? MidiActions.DefaultType(a) : MidiControlType.Button;
        if (action == MidiAction.Ptt || control.Kind != MidiKind.ControlChange || values.Count == 0)
            return new(control with { Type = MidiControlType.Button }, new EncoderSettings(), values);

        bool onlyOnOff = values.All(v => v is 0 or 127);
        if (onlyOnOff && (values.Contains(0) || released || expected == MidiControlType.Button) && values.Count <= 4)
            return new(control with { Type = MidiControlType.Button }, new EncoderSettings(), values);

        // Draaiknop/schuif: waarden lopen op of af over een flink bereik en herhalen zich (bijna) niet.
        // Een encoder blijft rond zijn midden en stuurt vaak dezelfde waarde (65 65 65).
        if (values.Count >= 4 && values.Distinct().Count() >= 4 && values.Max() - values.Min() >= 6)
        {
            int up = 0, down = 0, same = 0;
            for (int i = 1; i < values.Count; i++)
            {
                if (values[i] > values[i - 1]) up++;
                else if (values[i] < values[i - 1]) down++;
                else same++;
            }
            int n = values.Count - 1;
            if (Math.Max(up, down) >= 0.7 * n && same <= 0.2 * n)
                return new(control with { Type = MidiControlType.Knob }, new EncoderSettings(), values);
        }

        return new(control with { Type = MidiControlType.Encoder }, GuessCoding(values), values);
    }

    /// <summary>Codering raden uit wat de encoder stuurde.</summary>
    public static EncoderSettings GuessCoding(IReadOnlyList<int> values)
    {
        if (values.All(v => v is >= 40 and <= 88))
        {
            // Midden 64 stuurt 65 (rechts) en 63 (links); midden 65 stuurt 66 en 64.
            // 65 kan dus alleen midden 64 zijn, 64 alleen midden 65.
            bool center65 = !values.Contains(65) && (values.Contains(64) || values.Min() > 65);
            return new EncoderSettings(EncoderMode.Offset, center65 ? 65 : 64);
        }
        if (values.All(v => v is <= 15 or >= 112)) return new EncoderSettings(EncoderMode.TwosComplement);
        if (values.All(v => v is <= 15 or (>= 65 and <= 79))) return new EncoderSettings(EncoderMode.SignedBit);
        return new EncoderSettings(EncoderMode.Offset, 64);
    }
}
