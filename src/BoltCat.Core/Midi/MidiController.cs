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

/// <summary>MIDI instellingen (in settings.json).</summary>
public sealed class MidiSettings
{
    public bool Enabled { get; set; } = true;
    public string? Device { get; set; }
    public MidiControl? Vfo { get; set; }
    public EncoderSettings Encoder { get; set; } = new();
    public MidiControl? Ptt { get; set; }
    public PttMode PttMode { get; set; } = PttMode.Hold;

    /// <summary>Overige knoppen: band, mode, stap, split, A↔B, ...</summary>
    public List<MidiButton> Buttons { get; set; } = [];

    public MidiSettings Clone() => new()
    {
        Enabled = Enabled, Device = Device,
        // Oude instellingen hadden geen soort: de VFO-knop was altijd een encoder
        Vfo = Vfo is { Type: MidiControlType.Button } v ? v with { Type = MidiControlType.Encoder } : Vfo,
        Encoder = Encoder, Ptt = Ptt, PttMode = PttMode,
        Buttons = [.. Buttons],
    };

    public MidiControl? ButtonFor(MidiAction action) => Buttons.FirstOrDefault(b => b.Action == action)?.Control;
    public MidiButton? EntryFor(MidiAction action) => Buttons.FirstOrDefault(b => b.Action == action);

    /// <summary>Knop toewijzen. Een knop doet maar één ding: elders (ook PTT en VFO) wordt hij weggehaald.</summary>
    public void SetButton(MidiAction action, MidiControl control, EncoderSettings? encoder = null)
    {
        Buttons.RemoveAll(b => b.Action == action || b.Control.SameAddress(control));
        Buttons.Add(new MidiButton(action, control)
        {
            Encoder = control.Type == MidiControlType.Encoder ? encoder ?? new EncoderSettings() : null,
        });
        if (control.SameAddress(Ptt)) Ptt = null;
        if (control.SameAddress(Vfo)) Vfo = null;
    }

    public void ClearButton(MidiAction action) => Buttons.RemoveAll(b => b.Action == action);

    public void SetPtt(MidiControl control)
    {
        Buttons.RemoveAll(b => b.Control.SameAddress(control));
        if (control.SameAddress(Vfo)) Vfo = null;
        Ptt = control with { Type = MidiControlType.Button };
    }

    public void ClearPtt() => Ptt = null;

    /// <summary>VFO-knop: encoder (relatief) of draaiknop/schuif (absoluut).</summary>
    public void SetVfo(MidiControl control, EncoderSettings encoder)
    {
        Buttons.RemoveAll(b => b.Control.SameAddress(control));
        if (control.SameAddress(Ptt)) Ptt = null;
        Vfo = control.Type == MidiControlType.Knob ? control : control with { Type = MidiControlType.Encoder };
        Encoder = encoder;
    }

    public void ClearVfo() => Vfo = null;
}

/// <summary>
/// MIDI → radio:
///   VFO encoder: elke klik = stap (10/100/1000 Hz) × waarde van de encoder (sneller draaien = grotere sprong)
///   PTT knop   : vasthouden of aan/uit
/// Plus leren: VFO (rechtsom, dan linksom draaien) en PTT (knop indrukken).
/// </summary>
public sealed class MidiController : IDisposable
{
    private readonly RigController _rig;
    private readonly Func<int> _stepHz;
    private readonly object _lock = new();
    private IMidiInput? _input;
    private MidiSettings _settings = new();

    // Leren
    private enum LearnPhase { None, VfoRight, VfoLeft, Ptt, Button }
    private LearnPhase _phase;
    private MidiAction _learnAction;
    private MidiControl? _learnControl;
    private readonly List<int> _right = [], _left = [];
    private long _lastLearnMsg;
    private Timer? _learnTimer;
    private long _learnStarted;

    // Draaiknop/schuif (absoluut): vorige waarde per knop, om het verschil te bepalen
    private readonly Dictionary<(int, int), int> _knobLast = [];
    // Tempo-zones: tijdstip en richting van de vorige klik per knop
    private readonly Dictionary<(int, int), (long Ticks, int Sign)> _lastClick = [];
    // Delen van een stap (zone 0,5 = 2 klikken per stap) per knop
    private readonly Dictionary<(int, int), double> _carry = [];

    // Laatste bericht van de VFO-knop: zijn tweede CC (encoders die er twee sturen) is dan geen knop
    private long _lastVfoTick;

    public MidiController(RigController rig, Func<int> stepHz)
    {
        _rig = rig;
        _stepHz = stepHz;
    }

    public MidiSettings Settings => _settings;
    public string? OpenDevice => _input?.Name;
    public bool IsOpen => _input is not null;
    public bool IsLearning => _phase != LearnPhase.None;

    /// <summary>Elk binnenkomend bericht (voor de monitor en de MIDI LED). Achtergrondthread.</summary>
    public event Action<MidiMessage>? MessageReceived;

    /// <summary>Encoder gedecodeerd: knop, ms sinds vorige klik (null = eerste/langzaam), exacte stappen, gestuurde stappen.</summary>
    public event Action<MidiControl, double?, double, int>? EncoderDecoded;
    public event Action<string>? Notice;

    /// <summary>Een geleerde knop is ingedrukt (band, mode, stap, ...). Achtergrondthread.</summary>
    public event Action<MidiAction>? ActionTriggered;

    /// <summary>Voortgang van het leren ("Draai nu linksom…").</summary>
    public event Action<string>? LearnProgress;

    /// <summary>Leren klaar: geleerde instellingen (of null bij mislukken) + uitleg.</summary>
    public event Action<MidiSettings?, string>? LearnFinished;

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
    }

    // ── Berichten ─────────────────────────────────────────────────────────

    private void OnMessage(MidiMessage m)
    {
        MessageReceived?.Invoke(m);

        var s = _settings;
        if (s.Vfo is { } v && v.Matches(m)) _lastVfoTick = Environment.TickCount64;

        if (IsLearning)
        {
            Learn(m);
            return;
        }

        if (s.Vfo is { } vfo && vfo.Matches(m) && m.Kind == MidiKind.ControlChange)
        {
            int clicks = vfo.Type == MidiControlType.Knob
                ? KnobDelta(vfo, m.Value) * (s.Encoder.Invert ? -1 : 1)
                : DecodeTimed(vfo, s.Encoder, m.Value);
            if (clicks != 0) _rig.TuneBy((long)clicks * _stepHz());
            return;
        }

        if (s.Ptt is { } ptt && ptt.Matches(m))
        {
            if (s.PttMode == PttMode.Hold)
            {
                if (m.IsPress) _ = _rig.SetPttAsync(true);
                else if (m.IsRelease) _ = _rig.SetPttAsync(false);
            }
            else if (m.IsPress)
            {
                _ = _rig.SetPttAsync(!_rig.State.Ptt);
            }
            return;
        }

        foreach (var b in s.Buttons)
        {
            if (!b.Control.Matches(m)) continue;
            switch (b.Control.Type)
            {
                case MidiControlType.Encoder when m.Kind == MidiKind.ControlChange:
                    Turn(b.Action, DecodeTimed(b.Control, b.Encoder ?? new EncoderSettings(), m.Value));
                    break;
                case MidiControlType.Knob when m.Kind == MidiKind.ControlChange:
                    Turn(b.Action, KnobDelta(b.Control, m.Value));
                    break;
                default:
                    if (m.IsPress) ActionTriggered?.Invoke(b.Action);
                    break;
            }
            break;
        }
    }

    /// <summary>
    /// Encoder of draaiknop op een actie: rechtsom = de actie, linksom = de tegenhanger
    /// (omhoog ↔ omlaag). Acties zonder tegenhanger alleen rechtsom. Hooguit 5 per bericht.
    /// </summary>
    private void Turn(MidiAction action, int clicks)
    {
        if (clicks == 0) return;
        var target = clicks > 0 ? action : MidiActions.Opposite(action);
        if (target is not { } t) return;
        for (int i = 0; i < Math.Min(Math.Abs(clicks), 5); i++) ActionTriggered?.Invoke(t);
    }

    /// <summary>
    /// Encoder decoderen, met de tijd sinds de vorige klik in dezelfde richting voor tempo-zones.
    /// Een andere richting, of langer dan 1 s stil, telt als langzaam.
    /// </summary>
    private int DecodeTimed(MidiControl c, EncoderSettings enc, int value)
    {
        int sign = Math.Sign(enc.Raw(value));
        if (sign == 0) return 0;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double? ms = null;
        int steps;
        double amount;
        lock (_lastClick)
        {
            var key = (c.Channel, c.Number);
            bool sameDir = _lastClick.TryGetValue(key, out var last) && last.Sign == sign;
            if (sameDir)
            {
                var since = System.Diagnostics.Stopwatch.GetElapsedTime(last.Ticks, now).TotalMilliseconds;
                if (since < 1000) ms = since;
            }
            _lastClick[key] = (now, sign);

            // Delen van een stap optellen; bij een andere richting of na een pauze opnieuw beginnen
            amount = enc.Amount(value, ms);
            double carry = sameDir && ms is not null && _carry.TryGetValue(key, out var cr) ? cr : 0;
            // Eerste klik met een deel-stap: meteen 1 stap, anders voelt de knop dood aan
            if (carry == 0 && Math.Abs(amount) < 1 && ms is null) carry = Math.Sign(amount) * (1 - Math.Abs(amount));
            double total = carry + amount;
            steps = (int)Math.Truncate(total + Math.Sign(total) * 1e-9);
            _carry[key] = total - steps;
        }
        EncoderDecoded?.Invoke(c, ms, amount, steps);
        return steps;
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
    /// Hoort dit CC bericht bij de (geleerde) VFO-knop of het nummer ernaast?
    /// Sommige controllers sturen per klik twee CC's (bijv. CC 64 = 64/66 en CC 65 = 1/127).
    /// </summary>
    private bool IsEncoderLike(MidiMessage m)
    {
        if (m.Kind != MidiKind.ControlChange || _settings.Vfo is not { } vfo || vfo.Kind != MidiKind.ControlChange
            || m.Channel != vfo.Channel) return false;
        if (m.Number == vfo.Number) return true;
        // Het nummer ernaast alleen als de VFO-knop net ook iets stuurde: anders is het
        // gewoon een knop die toevallig CC 65 is (issue #14)
        return Math.Abs(m.Number - vfo.Number) == 1 && Environment.TickCount64 - _lastVfoTick < 400;
    }

    /// <summary>VFO leren: eerst een paar klikjes rechtsom, dan linksom.</summary>
    public void LearnVfo() => StartLearn(LearnPhase.VfoRight, "Draai de VFO-knop een paar klikjes RECHTSOM…");

    /// <summary>PTT leren: druk één keer op de knop.</summary>
    public void LearnPtt() => StartLearn(LearnPhase.Ptt, "Druk op de PTT-knop…");

    /// <summary>Knop leren voor een actie (band, mode, ...): druk één keer op de knop.</summary>
    public void LearnButton(MidiAction action)
    {
        _learnAction = action;
        StartLearn(LearnPhase.Button, $"Druk op de knop voor '{MidiActions.Label(action)}'…");
    }

    public void CancelLearn()
    {
        lock (_lock)
        {
            _phase = LearnPhase.None;
            _learnTimer?.Dispose();
            _learnTimer = null;
        }
    }

    private void StartLearn(LearnPhase phase, string prompt)
    {
        lock (_lock)
        {
            if (_input is null)
            {
                LearnFinished?.Invoke(null, "Kies eerst een MIDI apparaat.");
                return;
            }
            _phase = phase;
            _learnControl = null;
            _right.Clear();
            _left.Clear();
            _learnStarted = Environment.TickCount64;
            _lastLearnMsg = 0;
            _learnTimer?.Dispose();
            _learnTimer = new Timer(_ => LearnTick(), null, 200, 200);
        }
        LearnProgress?.Invoke(prompt);
    }

    private void Learn(MidiMessage m)
    {
        MidiSettings? done = null;
        string? doneMessage = null;
        string? progress = null;

        lock (_lock)
        {
            switch (_phase)
            {
                // De VFO-knop (of zijn tweede CC) is geen PTT: draaien tijdens PTT-leren negeren
                case LearnPhase.Ptt when m.IsPress && !IsEncoderLike(m):
                    done = _settings.Clone();
                    done.SetPtt(MidiControl.From(m));
                    doneMessage = $"PTT geleerd: {done.Ptt}";
                    _phase = LearnPhase.None;
                    break;

                case LearnPhase.Button when m.IsPress && !IsEncoderLike(m):
                    done = _settings.Clone();
                    var control = MidiControl.From(m);
                    done.SetButton(_learnAction, control);
                    doneMessage = $"{MidiActions.Label(_learnAction)}: {control}";
                    _phase = LearnPhase.None;
                    break;

                case LearnPhase.VfoRight or LearnPhase.VfoLeft when m.Kind == MidiKind.ControlChange:
                    _learnControl ??= MidiControl.From(m);
                    if (!_learnControl.Matches(m)) break; // andere knop: negeren
                    (_phase == LearnPhase.VfoRight ? _right : _left).Add(m.Value);
                    _lastLearnMsg = Environment.TickCount64;
                    progress = _phase == LearnPhase.VfoRight
                        ? $"Rechtsom: {string.Join(" ", _right.TakeLast(12))}"
                        : $"Linksom: {string.Join(" ", _left.TakeLast(12))}";
                    break;
            }
            if (_phase == LearnPhase.None) { _learnTimer?.Dispose(); _learnTimer = null; }
        }

        if (progress is not null) LearnProgress?.Invoke(progress);
        if (done is not null) LearnFinished?.Invoke(done, doneMessage!);
    }

    /// <summary>Fase wisselen zodra de knop even stilstaat (na minstens 3 berichten).</summary>
    private void LearnTick()
    {
        MidiSettings? done = null;
        string? message = null;
        string? progress = null;
        bool failed = false;

        lock (_lock)
        {
            if (_phase == LearnPhase.None) return;
            var now = Environment.TickCount64;

            if (now - _learnStarted > 20_000)
            {
                failed = true;
                message = _phase is LearnPhase.Ptt or LearnPhase.Button ? "Geen knop ontvangen." : "Te weinig ontvangen van de VFO-knop.";
                _phase = LearnPhase.None;
            }
            else if (_lastLearnMsg != 0 && now - _lastLearnMsg > 700)
            {
                if (_phase == LearnPhase.VfoRight && _right.Count >= 3)
                {
                    _phase = LearnPhase.VfoLeft;
                    _lastLearnMsg = 0;
                    progress = $"Rechtsom: {string.Join(" ", _right.TakeLast(12))}   — draai nu een paar klikjes LINKSOM…";
                }
                else if (_phase == LearnPhase.VfoLeft && _left.Count >= 3)
                {
                    var result = EncoderLearner.Infer(_right, _left);
                    if (result.Settings is { } enc)
                    {
                        done = _settings.Clone();
                        // Zelf ingestelde snelheidszones blijven bij opnieuw leren
                        done.SetVfo(_learnControl! with { Type = MidiControlType.Encoder }, enc with { Zones = _settings.Encoder.Zones, ZoneBasis = _settings.Encoder.ZoneBasis });
                        message = $"{done.Vfo}: {result.Message}";
                    }
                    else if (EncoderLearner.LooksAbsolute(_right, _left))
                    {
                        // Gewone draaiknop of schuif: het verschil tussen twee waarden is de stap
                        bool invert = _right.Count > 1 && _right[^1] < _right[0];
                        done = _settings.Clone();
                        done.SetVfo(_learnControl! with { Type = MidiControlType.Knob }, new EncoderSettings(Invert: invert));
                        message = $"{done.Vfo}: herkend als draaiknop/schuif (0–127)";
                    }
                    else
                    {
                        failed = true;
                        message = $"{_learnControl}: {result.Message}";
                    }
                    _phase = LearnPhase.None;
                }
            }
            if (_phase == LearnPhase.None) { _learnTimer?.Dispose(); _learnTimer = null; }
        }

        if (progress is not null) LearnProgress?.Invoke(progress);
        if (done is not null) LearnFinished?.Invoke(done, message!);
        else if (failed) LearnFinished?.Invoke(null, message!);
    }
}
