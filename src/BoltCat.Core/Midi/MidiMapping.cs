using System.Text.Json.Serialization;

namespace BoltCat.Core.Midi;

/// <summary>
/// Eén koppeling: deze knop op de controller → deze actie, met de instellingen die erbij horen.
/// Opzet en namen zoals in BoltSDR: type (knop/encoder/draaiknop), momentary/toggle, middenwaarde,
/// richting omkeren, stapfactor, pulsen per stap, throttle en zones.
/// </summary>
public sealed record MidiMapping(MidiAction Action, MidiControl Control)
{
    /// <summary>Knop: aan/uit (toggle) in plaats van vasthouden (momentary). Alleen bij PTT van belang.</summary>
    public bool Toggle { get; init; }

    /// <summary>
    /// Encoder: codering (midden 64/65, 1/127, 1/65), richting omkeren en zones.
    /// Zone-<see cref="EncoderZone.Steps"/> is hier de vermenigvuldiger: afwijking t/m UpTo → × Steps.
    /// </summary>
    public EncoderSettings Encoder { get; init; } = new();

    /// <summary>Stapfactor: 1000 = 1× de afstemstap uit het hoofdvenster, 500 = een halve, 2000 = dubbel.</summary>
    public int StepFactor { get; init; } = 1000;

    /// <summary>Pulsen per stap (bij vermenigvuldiger 1): 1 = elke puls een stap, 3 = drie klikjes voor één stap.</summary>
    public int PulsesPerStep { get; init; } = 1;

    /// <summary>VFO: stappen binnen deze tijd samen naar de radio sturen (ms). 0 = direct.</summary>
    public int ThrottleMs { get; init; } = 20;

    /// <summary>Standaard zones voor een nieuwe encoder (zoals BoltSDR): t/m 12 → ×1, t/m 30 → ×4, verder → ×10.</summary>
    public static readonly IReadOnlyList<EncoderZone> DefaultZones = [new(12, 1), new(30, 4), new(127, 10)];

    /// <summary>Een nieuwe koppeling met de standaardinstellingen voor dit soort bediening.</summary>
    public static MidiMapping Create(MidiAction action, MidiControl control, EncoderSettings? coding = null) =>
        new(action, control)
        {
            Encoder = (coding ?? new EncoderSettings()) with
            {
                Zones = control.Type == MidiControlType.Encoder ? coding?.Zones ?? DefaultZones : coding?.Zones,
            },
        };

    /// <summary>Korte omschrijving voor de lijst, bijv. "CC 64 · k1 · encoder rond 65 · 2 pulsen/stap".</summary>
    public string Describe()
    {
        var c = Control;
        var addr = c.Kind == MidiKind.ControlChange ? $"CC {c.Number}" : $"Noot {c.Number}";
        var parts = new List<string> { $"{addr} · k{c.Channel}" };
        switch (c.Type)
        {
            case MidiControlType.Button:
                parts.Add(Action == MidiAction.Ptt ? (Toggle ? "aan/uit" : "vasthouden") : "knop");
                break;
            case MidiControlType.Encoder:
                parts.Add($"encoder {Encoder.CodingText}");
                if (PulsesPerStep > 1) parts.Add($"{PulsesPerStep} pulsen/stap");
                break;
            case MidiControlType.Knob:
                parts.Add("draaiknop/schuif");
                break;
        }
        if (StepFactor != 1000 && c.Type != MidiControlType.Button) parts.Add($"×{StepFactor / 1000.0:0.###}");
        if (Encoder.Invert && c.Type != MidiControlType.Button) parts.Add("omgekeerd");
        return string.Join(" · ", parts);
    }
}

/// <summary>MIDI instellingen (in settings.json).</summary>
public sealed class MidiSettings
{
    public const string DefaultProfile = "Standaard";

    public bool Enabled { get; set; } = true;
    public string? Device { get; set; }

    /// <summary>Alle koppelingen: één knop per actie, één actie per knop.</summary>
    public List<MidiMapping> Mappings { get; set; } = [];

    /// <summary>Opgeslagen profielen (bijv. per controller) en het actieve profiel.</summary>
    public Dictionary<string, List<MidiMapping>> Profiles { get; set; } = [];
    public string ActiveProfile { get; set; } = DefaultProfile;

    // ── Oude opslag (tot v0.2.3): alleen lezen, wordt bij laden omgezet ──
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public MidiControl? Vfo { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public EncoderSettings? Encoder { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public MidiControl? Ptt { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public PttMode? PttMode { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<MidiButton>? Buttons { get; set; }

    public MidiSettings Clone()
    {
        var c = new MidiSettings
        {
            Enabled = Enabled,
            Device = Device,
            Mappings = [.. Mappings],
            Profiles = Profiles.ToDictionary(p => p.Key, p => new List<MidiMapping>(p.Value)),
            ActiveProfile = ActiveProfile,
            Vfo = Vfo, Encoder = Encoder, Ptt = Ptt, PttMode = PttMode,
            Buttons = Buttons is null ? null : [.. Buttons],
        };
        c.Migrate();
        return c;
    }

    /// <summary>VFO, PTT en knoppen uit de oude opslag omzetten naar koppelingen.</summary>
    public void Migrate()
    {
        if (Vfo is { } vfo)
        {
            var type = vfo.Type == MidiControlType.Knob ? MidiControlType.Knob : MidiControlType.Encoder;
            // Oude zones gaven 'stappen'; hier is dat de vermenigvuldiger: zelfde gedrag
            Set(new MidiMapping(MidiAction.Tune, vfo with { Type = type }) { Encoder = Encoder ?? new EncoderSettings(), ThrottleMs = 0 });
        }
        if (Ptt is { } ptt)
            Set(new MidiMapping(MidiAction.Ptt, ptt with { Type = MidiControlType.Button }) { Toggle = PttMode == global::BoltCat.Core.Midi.PttMode.Toggle });
        foreach (var b in Buttons ?? [])
            Set(new MidiMapping(b.Action, b.Control) { Encoder = b.Encoder ?? new EncoderSettings() });
        Vfo = null; Encoder = null; Ptt = null; PttMode = null; Buttons = null;
    }

    public MidiMapping? MappingFor(MidiAction action) => Mappings.FirstOrDefault(m => m.Action == action);

    /// <summary>Koppeling opslaan. Een actie heeft één knop, een knop doet één ding: oude koppelingen gaan weg.</summary>
    public void Set(MidiMapping mapping)
    {
        Mappings.RemoveAll(m => m.Action == mapping.Action || m.Control.SameAddress(mapping.Control));
        Mappings.Add(mapping);
    }

    public void Remove(MidiAction action) => Mappings.RemoveAll(m => m.Action == action);

    // ── Profielen ─────────────────────────────────────────────────────────

    [JsonIgnore]
    public IReadOnlyList<string> ProfileNames =>
        [.. Profiles.Keys.Append(DefaultProfile).Append(ActiveProfile).Distinct().OrderBy(n => n != DefaultProfile).ThenBy(n => n)];

    /// <summary>Huidige koppelingen bewaren onder deze naam (en dat profiel actief maken).</summary>
    public void SaveProfile(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return;
        Profiles[name] = [.. Mappings];
        ActiveProfile = name;
    }

    /// <summary>Profiel laden: de koppelingen van dat profiel worden de huidige.</summary>
    public void LoadProfile(string name)
    {
        Mappings = Profiles.TryGetValue(name, out var list) ? [.. list] : [];
        ActiveProfile = name;
    }

    /// <summary>Profiel verwijderen ("Standaard" niet). Was het actief, dan terug naar Standaard.</summary>
    public void DeleteProfile(string name)
    {
        if (name == DefaultProfile) return;
        Profiles.Remove(name);
        if (ActiveProfile == name) LoadProfile(DefaultProfile);
    }
}
