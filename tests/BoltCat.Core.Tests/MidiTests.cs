using BoltCat.Core.Midi;

namespace BoltCat.Core.Tests;

public class MidiTests
{
    // ── Encoder decoderen ─────────────────────────────────────────────────

    [Theory]
    [InlineData(65, 1)] [InlineData(63, -1)] [InlineData(70, 6)] [InlineData(58, -6)] [InlineData(64, 0)]
    public void Offset_64(int value, int clicks) =>
        Assert.Equal(clicks, new EncoderSettings(EncoderMode.Offset, 64).Decode(value));

    [Theory]
    [InlineData(66, 1)] [InlineData(64, -1)] [InlineData(65, 0)]
    public void Offset_65_voor_64_66(int value, int clicks) =>
        Assert.Equal(clicks, new EncoderSettings(EncoderMode.Offset, 65).Decode(value));

    [Theory]
    [InlineData(65, 1)] [InlineData(64, -1)] [InlineData(67, 3)]
    public void Offset_tussen_64_en_65(int value, int clicks) =>
        Assert.Equal(clicks, new EncoderSettings(EncoderMode.Offset, 64.5).Decode(value));

    [Theory]
    [InlineData(1, 1)] [InlineData(3, 3)] [InlineData(127, -1)] [InlineData(125, -3)] [InlineData(0, 0)]
    public void Twos_complement_1_127(int value, int clicks) =>
        Assert.Equal(clicks, new EncoderSettings(EncoderMode.TwosComplement).Decode(value));

    [Theory]
    [InlineData(1, 1)] [InlineData(65, -1)] [InlineData(67, -3)]
    public void Signed_bit(int value, int clicks) =>
        Assert.Equal(clicks, new EncoderSettings(EncoderMode.SignedBit).Decode(value));

    [Fact]
    public void Omgedraaid() =>
        Assert.Equal(-1, new EncoderSettings(EncoderMode.Offset, 64, Invert: true).Decode(65));

    // ── Encoder herkennen ─────────────────────────────────────────────────

    [Theory]
    [InlineData(new[] { 65, 65, 65 }, new[] { 63, 63, 63 }, EncoderMode.Offset, 64.0, false)]
    [InlineData(new[] { 66, 66, 66 }, new[] { 64, 64, 64 }, EncoderMode.Offset, 65.0, false)]
    [InlineData(new[] { 65, 68, 72, 66 }, new[] { 62, 58, 63 }, EncoderMode.Offset, 64.0, false)] // snelheid
    [InlineData(new[] { 65, 65 }, new[] { 64, 64, 64 }, EncoderMode.Offset, 64.5, false)]
    [InlineData(new[] { 1, 1, 2 }, new[] { 127, 127, 126 }, EncoderMode.TwosComplement, 64.0, false)]
    [InlineData(new[] { 1, 1, 1 }, new[] { 65, 65, 66 }, EncoderMode.SignedBit, 64.0, false)]
    [InlineData(new[] { 63, 63, 63 }, new[] { 65, 65, 65 }, EncoderMode.Offset, 64.0, true)]  // andersom
    [InlineData(new[] { 127, 127 }, new[] { 1, 1, 1 }, EncoderMode.TwosComplement, 64.0, true)]
    public void Herkent_encoder(int[] right, int[] left, EncoderMode mode, double center, bool invert)
    {
        var r = EncoderLearner.Infer(right, left);
        Assert.NotNull(r.Settings);
        Assert.Equal(mode, r.Settings!.Mode);
        if (mode == EncoderMode.Offset) Assert.Equal(center, r.Settings.Center, 3);
        Assert.Equal(invert, r.Settings.Invert);

        // Rechtsom geeft altijd omhoog
        Assert.All(right, v => Assert.True(r.Settings.Decode(v) > 0, $"{v} → {r.Settings.Decode(v)}"));
        Assert.All(left, v => Assert.True(r.Settings.Decode(v) < 0, $"{v} → {r.Settings.Decode(v)}"));
    }

    [Fact]
    public void Gewone_draaiknop_wordt_niet_herkend()
    {
        var r = EncoderLearner.Infer([40, 45, 50, 55], [55, 50, 45, 40]);
        Assert.Null(r.Settings);
        Assert.Contains("0–127", r.Message);
    }

    // ── Parser ────────────────────────────────────────────────────────────

    [Fact]
    public void Parser_running_status_en_note_on_0()
    {
        var p = new MidiParser();
        // CC 16 ch1 = 65, running status: 63; Note On 60 vel 100; Note On 60 vel 0; clock ertussen
        var msgs = p.Feed([0xB0, 16, 65, 16, 63, 0xF8, 0x90, 60, 100, 60, 0]).ToList();
        Assert.Equal(4, msgs.Count);
        Assert.Equal(new MidiMessage(MidiKind.ControlChange, 1, 16, 65), msgs[0]);
        Assert.Equal(63, msgs[1].Value);
        Assert.True(msgs[2].IsPress);
        Assert.True(msgs[3].IsRelease);
    }

    [Fact]
    public void Winmm_short_message()
    {
        var m = MidiMessage.FromShort(0xB1 | (20 << 8) | (127 << 16));
        Assert.Equal(new MidiMessage(MidiKind.ControlChange, 2, 20, 127), m);
    }

    [Fact]
    public void Apparaten_opsommen_crasht_niet() => Assert.NotNull(MidiDevices.List());

    // ── MidiController met nep-controller en nep-radio ────────────────────

    private sealed class FakeMidi : IMidiInput
    {
        public string Name => "Nep controller";
        public event Action<MidiMessage>? Received;
        public void Send(MidiKind kind, int number, int value, int channel = 1) => Received?.Invoke(new(kind, channel, number, value));
        public void Dispose() { }
    }

    private static async Task<(FakeRigctld fake, RigController rig, MidiController midi, FakeMidi input)> Setup(MidiSettings settings, int step = 100)
    {
        var fake = new FakeRigctld();
        var rig = new RigController();
        await rig.ConnectAsync(new RigConnectionSettings { Model = 1, TcpPort = fake.Port });
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!rig.State.Connected && DateTime.UtcNow < deadline) await Task.Delay(20);

        var midi = new MidiController(rig, () => step);
        midi.Apply(settings);
        var input = new FakeMidi();
        midi.Attach(input);
        return (fake, rig, midi, input);
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(20);
        }
    }

    private static MidiControl Cc(int nr, MidiControlType t = MidiControlType.Button, int ch = 1) =>
        new(MidiKind.ControlChange, ch, nr) { Type = t };
    private static MidiControl Note(int nr) => new(MidiKind.NoteOn, 1, nr);

    private static MidiSettings With(params MidiMapping[] maps)
    {
        var s = new MidiSettings();
        foreach (var m in maps) s.Set(m);
        return s;
    }

    // ── Afstemmen ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Vfo_encoder_stemt_af_met_stapgrootte()
    {
        var map = new MidiMapping(MidiAction.Tune, Cc(16, MidiControlType.Encoder)) { Encoder = new(EncoderMode.Offset, 64), ThrottleMs = 0 };
        var (fake, rig, midi, input) = await Setup(With(map), step: 100);
        await using var _f = fake; await using var _r = rig; using var _m = midi;

        input.Send(MidiKind.ControlChange, 16, 65);   // +1 × 100
        input.Send(MidiKind.ControlChange, 16, 67);   // +3 × 100 (geen zones: afwijking = stappen)
        input.Send(MidiKind.ControlChange, 16, 63);   // −1
        Assert.Equal(14_074_300, rig.DisplayFrequency);
        await Until(() => fake.FreqA == 14_074_300);
    }

    [Fact]
    public async Task Pulsen_per_stap_drie_klikjes_is_een_stap()
    {
        var map = new MidiMapping(MidiAction.Tune, Cc(16, MidiControlType.Encoder))
        {
            Encoder = new EncoderSettings(EncoderMode.Offset, 64) { Zones = MidiMapping.DefaultZones },
            PulsesPerStep = 3, ThrottleMs = 0,
        };
        var (fake, rig, midi, input) = await Setup(With(map), step: 100);
        await using var _f = fake; await using var _r = rig; using var _m = midi;

        input.Send(MidiKind.ControlChange, 16, 65);
        input.Send(MidiKind.ControlChange, 16, 65);
        Assert.Equal(14_074_000, rig.DisplayFrequency);  // nog niets
        input.Send(MidiKind.ControlChange, 16, 65);
        Assert.Equal(14_074_100, rig.DisplayFrequency);  // derde puls: 1 stap
        input.Send(MidiKind.ControlChange, 16, 63);       // andere richting begint opnieuw
        input.Send(MidiKind.ControlChange, 16, 63);
        Assert.Equal(14_074_100, rig.DisplayFrequency);
        input.Send(MidiKind.ControlChange, 16, 64 + 20);  // snel (afwijking 20 → zone ×4): meteen 4 stappen
        Assert.Equal(14_074_500, rig.DisplayFrequency);
    }

    [Fact]
    public async Task Stapfactor_en_omkeren()
    {
        var map = new MidiMapping(MidiAction.Tune, Cc(16, MidiControlType.Encoder))
        {
            Encoder = new EncoderSettings(EncoderMode.TwosComplement, Invert: true), StepFactor = 500, ThrottleMs = 0,
        };
        var (fake, rig, midi, input) = await Setup(With(map), step: 100);
        await using var _f = fake; await using var _r = rig; using var _m = midi;

        input.Send(MidiKind.ControlChange, 16, 127);  // linksom, omgekeerd → omhoog, ½ × 100 Hz
        input.Send(MidiKind.ControlChange, 16, 127);
        Assert.Equal(14_074_100, rig.DisplayFrequency);
    }

    [Fact]
    public async Task Throttle_stuurt_stappen_samen()
    {
        var map = new MidiMapping(MidiAction.Tune, Cc(16, MidiControlType.Encoder)) { Encoder = new(EncoderMode.Offset, 64), ThrottleMs = 200 };
        var (fake, rig, midi, input) = await Setup(With(map), step: 100);
        await using var _f = fake; await using var _r = rig; using var _m = midi;

        for (int i = 0; i < 5; i++) input.Send(MidiKind.ControlChange, 16, 65);
        Assert.Equal(14_074_000, rig.DisplayFrequency);  // nog in de throttle
        await Until(() => rig.DisplayFrequency == 14_074_500);
    }

    [Fact]
    public async Task Draaiknop_absoluut_als_vfo()
    {
        var map = new MidiMapping(MidiAction.Tune, Cc(7, MidiControlType.Knob)) { ThrottleMs = 0 };
        var (fake, rig, midi, input) = await Setup(With(map), step: 100);
        await using var _f = fake; await using var _r = rig; using var _m = midi;

        input.Send(MidiKind.ControlChange, 7, 40);    // eerste waarde: alleen onthouden
        input.Send(MidiKind.ControlChange, 7, 43);    // +3
        input.Send(MidiKind.ControlChange, 7, 42);    // −1
        Assert.Equal(14_074_200, rig.DisplayFrequency);
    }

    // ── PTT en knoppen ────────────────────────────────────────────────────

    [Fact]
    public async Task Ptt_vasthouden()
    {
        var (fake, rig, midi, input) = await Setup(With(new MidiMapping(MidiAction.Ptt, Note(48))));
        await using var _f = fake; await using var _r = rig; using var _m = midi;

        input.Send(MidiKind.NoteOn, 48, 100);
        await Until(() => fake.Ptt);
        input.Send(MidiKind.NoteOff, 48, 0);
        await Until(() => !fake.Ptt);
    }

    [Fact]
    public async Task Ptt_aan_uit_met_cc_knop()
    {
        var (fake, rig, midi, input) = await Setup(With(new MidiMapping(MidiAction.Ptt, Cc(30)) { Toggle = true }));
        await using var _f = fake; await using var _r = rig; using var _m = midi;

        input.Send(MidiKind.ControlChange, 30, 127);
        input.Send(MidiKind.ControlChange, 30, 0);
        await Until(() => fake.Ptt && rig.State.Ptt);
        input.Send(MidiKind.ControlChange, 30, 127);
        await Until(() => !fake.Ptt);
    }

    [Fact]
    public async Task Knop_geeft_actie_en_encoder_op_band_draait_beide_kanten()
    {
        var (fake, rig, midi, input) = await Setup(With(
            new MidiMapping(MidiAction.Split, Note(40)),
            new MidiMapping(MidiAction.BandUp, Cc(20, MidiControlType.Encoder)) { Encoder = new(EncoderMode.TwosComplement), PulsesPerStep = 2 },
            new MidiMapping(MidiAction.ModeNext, Cc(21, MidiControlType.Encoder)) { Encoder = new(EncoderMode.TwosComplement) }));
        await using var _f = fake; await using var _r = rig; using var _m = midi;

        var actions = new System.Collections.Concurrent.ConcurrentQueue<MidiAction>();
        midi.ActionTriggered += actions.Enqueue;
        input.Send(MidiKind.NoteOn, 40, 100);
        input.Send(MidiKind.NoteOff, 40, 0);          // loslaten doet niets
        input.Send(MidiKind.ControlChange, 20, 1);    // 1e puls (2 per stap)
        input.Send(MidiKind.ControlChange, 20, 1);    // → band omhoog
        input.Send(MidiKind.ControlChange, 20, 127);
        input.Send(MidiKind.ControlChange, 20, 127);  // → band omlaag
        input.Send(MidiKind.ControlChange, 21, 2);    // 2 → 2× volgende mode
        input.Send(MidiKind.ControlChange, 21, 127);  // linksom, geen tegenhanger → niets
        Assert.Equal(new[] { MidiAction.Split, MidiAction.BandUp, MidiAction.BandDown, MidiAction.ModeNext, MidiAction.ModeNext }, actions);
    }

    // ── Leren ─────────────────────────────────────────────────────────────

    private static Task<(MidiAction? Action, MidiLearnResult? Result, string Message)> NextLearned(MidiController midi)
    {
        var tcs = new TaskCompletionSource<(MidiAction?, MidiLearnResult?, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        midi.Learned += (a, r, msg) => tcs.TrySetResult((a, r, msg));
        return tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Leren_encoder_voor_afstemmen()
    {
        var (fake, rig, midi, input) = await Setup(new MidiSettings());
        await using var _f = fake; await using var _r = rig; using var _m = midi;

        var learned = NextLearned(midi);
        midi.StartLearn(MidiAction.Tune);
        input.Send(MidiKind.NoteOff, 50, 0);           // loslaten van een vorige knop: negeren
        foreach (var v in new[] { 66, 66, 67, 64, 64 }) input.Send(MidiKind.ControlChange, 64, v);
        input.Send(MidiKind.ControlChange, 70, 127);   // andere knop tijdens het luisteren: negeren
        var (action, r, _) = await learned;
        Assert.Equal(MidiAction.Tune, action);
        Assert.Equal(Cc(64, MidiControlType.Encoder), r!.Control);
        Assert.Equal(new EncoderSettings(EncoderMode.Offset, 65), r.Coding);
    }

    [Fact]
    public async Task Leren_knop_en_ptt()
    {
        var (fake, rig, midi, input) = await Setup(new MidiSettings());
        await using var _f = fake; await using var _r = rig; using var _m = midi;

        var learned = NextLearned(midi);
        midi.StartLearn(MidiAction.BandUp);
        input.Send(MidiKind.ControlChange, 30, 127);
        input.Send(MidiKind.ControlChange, 30, 0);
        var (_, r, _) = await learned;
        Assert.Equal(Cc(30), r!.Control);

        learned = NextLearned(midi);
        midi.StartLearn(MidiAction.Ptt);
        input.Send(MidiKind.NoteOn, 48, 90);
        input.Send(MidiKind.NoteOff, 48, 0);
        (_, r, _) = await learned;
        Assert.Equal(Note(48), r!.Control);
    }

    [Fact]
    public async Task Tweede_cc_van_de_vfo_is_geen_knop()
    {
        // Controller stuurt per klik CC 64 (64/66) en CC 65 (1/127)
        var (fake, rig, midi, input) = await Setup(With(
            new MidiMapping(MidiAction.Tune, Cc(64, MidiControlType.Encoder)) { Encoder = new(EncoderMode.Offset, 65), ThrottleMs = 0 }));
        await using var _f = fake; await using var _r = rig; using var _m = midi;

        var learned = NextLearned(midi);
        midi.StartLearn(MidiAction.Split);
        input.Send(MidiKind.ControlChange, 64, 66);   // VFO draait …
        input.Send(MidiKind.ControlChange, 65, 1);    // … met zijn tweede CC: negeren
        await Task.Delay(500);                        // VFO staat stil
        input.Send(MidiKind.ControlChange, 65, 127);  // nu is CC 65 een knop
        input.Send(MidiKind.ControlChange, 65, 0);
        var (_, r, _) = await learned;
        Assert.Equal(Cc(65), r!.Control);
    }

    [Theory]
    [InlineData(new[] { 65, 65, 66 }, EncoderMode.Offset, 64.0)]
    [InlineData(new[] { 63, 63 }, EncoderMode.Offset, 64.0)]
    [InlineData(new[] { 66, 66, 68 }, EncoderMode.Offset, 65.0)]
    [InlineData(new[] { 64, 64 }, EncoderMode.Offset, 65.0)]
    [InlineData(new[] { 1, 1, 2 }, EncoderMode.TwosComplement, 64.0)]
    [InlineData(new[] { 127, 127, 126 }, EncoderMode.TwosComplement, 64.0)]
    [InlineData(new[] { 1, 65, 66 }, EncoderMode.SignedBit, 64.0)]
    public void Codering_raden(int[] values, EncoderMode mode, double center)
    {
        var e = MidiController.GuessCoding(values);
        Assert.Equal(mode, e.Mode);
        if (mode == EncoderMode.Offset) Assert.Equal(center, e.Center);
    }

    [Fact]
    public void Soort_raden()
    {
        Assert.Equal(MidiControlType.Button, MidiController.Classify(Cc(30), [127, 0], true, MidiAction.BandUp).Control.Type);
        Assert.Equal(MidiControlType.Button, MidiController.Classify(Note(30), [], true, MidiAction.Tune).Control.Type);
        Assert.Equal(MidiControlType.Encoder, MidiController.Classify(Cc(16), [65, 65, 65], false, MidiAction.Tune).Control.Type);
        Assert.Equal(MidiControlType.Encoder, MidiController.Classify(Cc(16), [127, 127, 127], false, MidiAction.Tune).Control.Type);
        Assert.Equal(MidiControlType.Knob, MidiController.Classify(Cc(7), [40, 41, 42, 43, 45, 46], false, MidiAction.Tune).Control.Type);
        Assert.Equal(MidiControlType.Button, MidiController.Classify(Cc(16), [65, 66], false, MidiAction.Ptt).Control.Type);
    }

    // ── Instellingen ──────────────────────────────────────────────────────

    [Fact]
    public void Een_knop_doet_maar_een_ding_en_een_commando_heeft_een_knop()
    {
        var s = new MidiSettings();
        s.Set(new MidiMapping(MidiAction.BandUp, Note(37)));
        s.Set(new MidiMapping(MidiAction.BandDown, Note(37)));   // zelfde knop → BandUp weg
        Assert.Null(s.MappingFor(MidiAction.BandUp));
        s.Set(new MidiMapping(MidiAction.BandDown, Note(38)));   // zelfde commando → oude knop weg
        Assert.Single(s.Mappings);
        Assert.Equal(Note(38), s.MappingFor(MidiAction.BandDown)!.Control);
        s.Remove(MidiAction.BandDown);
        Assert.Empty(s.Mappings);
    }

    [Theory]
    [InlineData(14_200_000L, 1, "17")]
    [InlineData(14_200_000L, -1, "30")]
    [InlineData(1_840_000L, -1, "160")]     // onderste band: blijft
    [InlineData(432_200_000L, 1, "70")]     // bovenste band: blijft
    [InlineData(11_000_000L, 1, "20")]      // buiten band: eerstvolgende erboven
    [InlineData(11_000_000L, -1, "30")]     // buiten band: eerstvolgende eronder
    public void Volgende_band(long hz, int dir, string expected) =>
        Assert.Equal(expected, MidiActions.NextBand(hz, dir).Name);

    [Fact]
    public void Koppelingen_en_profielen_in_json()
    {
        var s = new MidiSettings { Device = "DJControl" };
        s.Set(new MidiMapping(MidiAction.Tune, Cc(16, MidiControlType.Encoder))
        {
            Encoder = new EncoderSettings(EncoderMode.Offset, 65, true) { Zones = MidiMapping.DefaultZones },
            PulsesPerStep = 3, StepFactor = 500, ThrottleMs = 30,
        });
        s.Set(new MidiMapping(MidiAction.Ptt, Note(48)) { Toggle = true });
        s.SaveProfile("DJ");
        var json = System.Text.Json.JsonSerializer.Serialize(s);
        Assert.Contains("\"Tune\"", json);
        Assert.DoesNotContain("\"Vfo\"", json);   // oude velden niet meer schrijven

        var back = System.Text.Json.JsonSerializer.Deserialize<MidiSettings>(json)!.Clone();
        var tune = back.MappingFor(MidiAction.Tune)!;
        Assert.Equal(MidiControlType.Encoder, tune.Control.Type);
        Assert.Equal(3, tune.PulsesPerStep);
        Assert.Equal(500, tune.StepFactor);
        Assert.Equal(30, tune.ThrottleMs);
        Assert.Equal(s.MappingFor(MidiAction.Tune)!.Encoder, tune.Encoder);
        Assert.True(back.MappingFor(MidiAction.Ptt)!.Toggle);
        Assert.Equal("DJ", back.ActiveProfile);
        Assert.Equal(2, back.Profiles["DJ"].Count);
    }

    [Fact]
    public void Profielen_laden_en_verwijderen()
    {
        var s = new MidiSettings();
        s.Set(new MidiMapping(MidiAction.Split, Note(1)));
        s.SaveProfile("A");
        s.Remove(MidiAction.Split);
        s.Set(new MidiMapping(MidiAction.SwapAB, Note(2)));
        s.SaveProfile("B");
        s.LoadProfile("A");
        Assert.NotNull(s.MappingFor(MidiAction.Split));
        Assert.Null(s.MappingFor(MidiAction.SwapAB));
        Assert.Contains("B", s.ProfileNames);
        Assert.Equal(MidiSettings.DefaultProfile, s.ProfileNames[0]);
        s.DeleteProfile("A");
        Assert.Equal(MidiSettings.DefaultProfile, s.ActiveProfile);
        s.DeleteProfile(MidiSettings.DefaultProfile);   // Standaard kan niet weg
        Assert.Contains(MidiSettings.DefaultProfile, s.ProfileNames);
    }

    [Fact]
    public void Oude_instellingen_worden_koppelingen()
    {
        const string old = """
        {
          "Device": "Nep",
          "Vfo": { "Kind": "ControlChange", "Channel": 1, "Number": 64, "Type": "Encoder" },
          "Encoder": { "Mode": "Offset", "Center": 65, "Invert": false },
          "Ptt": { "Kind": "NoteOn", "Channel": 1, "Number": 48 },
          "PttMode": "Toggle",
          "Buttons": [ { "Action": "BandUp", "Control": { "Kind": "NoteOn", "Channel": 1, "Number": 40 } } ]
        }
        """;
        var s = System.Text.Json.JsonSerializer.Deserialize<MidiSettings>(old)!.Clone();
        Assert.Null(s.Vfo);
        Assert.Equal(3, s.Mappings.Count);
        var tune = s.MappingFor(MidiAction.Tune)!;
        Assert.Equal(Cc(64, MidiControlType.Encoder), tune.Control);
        Assert.Equal(65, tune.Encoder.Center);
        Assert.True(s.MappingFor(MidiAction.Ptt)!.Toggle);
        Assert.Equal(Note(40), s.MappingFor(MidiAction.BandUp)!.Control);
    }

    // ── Zones ─────────────────────────────────────────────────────────────

    [Fact]
    public void Zones_omschrijving()
    {
        var enc = new EncoderSettings(EncoderMode.Offset, 65) { Zones = MidiMapping.DefaultZones };
        var d = enc.DescribeZones();
        Assert.Contains("rechtsom 66–77 → ×1, 78–95 → ×4, 96–127 → ×10", d);
        Assert.Contains("linksom 64–53 → ×1", d);
    }

    [Fact]
    public void Omschrijving_in_de_lijst()
    {
        var m = new MidiMapping(MidiAction.Tune, Cc(64, MidiControlType.Encoder)) { Encoder = new(EncoderMode.Offset, 65), PulsesPerStep = 3 };
        Assert.Equal("CC 64 · k1 · encoder rond 65 · 3 pulsen/stap", m.Describe());
        Assert.Equal("Noot 48 · k1 · aan/uit", new MidiMapping(MidiAction.Ptt, Note(48)) { Toggle = true }.Describe());
    }
}
