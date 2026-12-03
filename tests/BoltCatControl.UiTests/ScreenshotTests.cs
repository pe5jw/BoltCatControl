using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using BoltCat.Core;
using BoltCat.Core.Midi;

[assembly: AvaloniaTestApplication(typeof(BoltCatControl.UiTests.TestAppBuilder))]

namespace BoltCatControl.UiTests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Rendert het hoofdvenster in een paar toestanden naar PNG (CI artifact "screenshots-…"),
/// zodat de layout te bekijken is zonder de app te starten.
/// </summary>
public class ScreenshotTests
{
    private static string Dir
    {
        get
        {
            var dir = Environment.GetEnvironmentVariable("BOLTCAT_SCREENSHOT_DIR") is { Length: > 0 } d
                ? d : Path.Combine(AppContext.BaseDirectory, "screenshots");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    // Nooit de echte settings.json van de gebruiker overschrijven
    private static readonly string TempSettings = Path.Combine(Path.GetTempPath(), $"boltcat-uitest-{Guid.NewGuid():N}.json");

    private static AppSettings Ft897() => new()
    {
        RigModel = 1043, RigName = "Yaesu FT-897D", SerialPort = "COM7", Baud = 9600, AutoConnect = false,
        StoragePath = TempSettings,
    };

    private static void Capture(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var path = Path.Combine(Dir, name + ".png");
        frame!.Save(path);
        Assert.True(File.Exists(path));
    }

    private static MainWindow Open(AppSettings settings, RigState state)
    {
        var window = new MainWindow(new RigController(), settings, autoStart: false);
        window.Show();
        window.ApplyState(state);
        return window;
    }

    [AvaloniaFact]
    public void Ontvangen_20m()
    {
        var w = Open(Ft897(), new RigState
        {
            Connected = true, FrequencyA = 14_236_000, Mode = "USB", Passband = 0, StrengthDb = -12,
        });
        w.ShowNoticeForTest("Hamlib cache 1000 ms -> 100 ms");
        Capture(w, "1-ontvangen-20m");
        w.Close();
    }

    [AvaloniaFact]
    public void Zenden_split()
    {
        var w = Open(new AppSettings { RigModel = 1028, RigName = "Yaesu FT-950", SerialPort = "COM3", Baud = 38400, VfoMode = true, StoragePath = TempSettings },
            new RigState
            {
                Connected = true, FrequencyA = 7_074_000, FrequencyB = 7_076_500, Mode = "PKTUSB", Passband = 3000,
                Ptt = true, Split = true, TxVfo = Vfo.B, StrengthDb = 60,
            });
        Capture(w, "2-zenden-split");
        w.Close();
    }

    [AvaloniaFact]
    public void Radio_reageert_niet()
    {
        var w = Open(Ft897(), new RigState
        {
            Connected = true, FrequencyA = 3_650_000, Mode = "LSB", StrengthDb = 10,
            Error = "Radio reageert niet: rigctld 'get_freq': timeout naar de radio (RPRT -5)",
        });
        Capture(w, "3-radio-reageert-niet");
        w.Close();
    }

    [AvaloniaFact]
    public void Hamlib_ontbreekt_balk()
    {
        var w = Open(Ft897(), RigState.Disconnected());
        w.ShowSetup("Hamlib (rigctld) ontbreekt op dit systeem. BoltCatControl heeft het nodig om met de radio te praten.",
            "Hamlib installeren", () => Task.CompletedTask, "sudo apt-get install -y libhamlib-utils");
        Capture(w, "4b-hamlib-ontbreekt");
        w.Close();
    }

    [AvaloniaFact]
    public void Niet_verbonden()
    {
        var w = Open(Ft897(), RigState.Disconnected("rigctld stopte direct (exit code 2). Klopt de COM poort, de baudrate en het model?"));
        Capture(w, "4-niet-verbonden");
        w.Close();
    }

    [AvaloniaFact]
    public void Thema_cyaan()
    {
        BoltThemesApply("Cyan");
        var w = Open(Ft897(), new RigState { Connected = true, FrequencyA = 432_200_000, Mode = "FM", StrengthDb = -30 });
        Capture(w, "5-thema-cyaan-70cm");
        w.Close();
        BoltThemesApply("Amber");
    }

    [AvaloniaTheory]
    [InlineData("Amber")] [InlineData("Cyan")] [InlineData("Green")]
    [InlineData("Red")] [InlineData("Orange")] [InlineData("Blue")]
    [InlineData("Purple")] [InlineData("Magenta")] [InlineData("Mono")]
    public void Alle_themas(string name)
    {
        BoltThemesApply(name);
        var w = Open(Ft897(), new RigState { Connected = true, FrequencyA = 14_236_000, FrequencyB = 14_250_000, Mode = "USB", StrengthDb = -12 });
        Capture(w, $"12-thema-{name.ToLowerInvariant()}");
        w.Close();
        BoltThemesApply("Amber");
    }

    [AvaloniaFact]
    public void Midi_lijst_en_bewerken()
    {
        var settings = Ft897();
        settings.Midi.Set(new MidiMapping(MidiAction.Tune, new MidiControl(MidiKind.ControlChange, 1, 64) { Type = MidiControlType.Encoder })
        {
            Encoder = new EncoderSettings(EncoderMode.Offset, 65) { Zones = MidiMapping.DefaultZones },
            PulsesPerStep = 3,
        });
        settings.Midi.Set(new MidiMapping(MidiAction.Ptt, new MidiControl(MidiKind.NoteOn, 1, 67)) { Toggle = true });
        settings.Midi.Set(new MidiMapping(MidiAction.BandUp, new MidiControl(MidiKind.ControlChange, 1, 20) { Type = MidiControlType.Encoder })
        {
            Encoder = new EncoderSettings(EncoderMode.TwosComplement),
        });
        settings.Midi.Set(new MidiMapping(MidiAction.Split, new MidiControl(MidiKind.NoteOn, 1, 40)));
        settings.Midi.SaveProfile("DJControl");

        var w = new SettingsWindow(settings);
        w.Show();
        w.SelectTab(1);
        w.Height = 1400; // hele lijst in beeld
        Capture(w, "13-midi-lijst");
        w.Height = 700;

        var d = w.EditDialogForTest(MidiAction.Tune);
        d.Show();
        Capture(d, "13c-midi-bewerken-encoder");
        d.Close();
        var k = w.EditDialogForTest(MidiAction.Ptt);
        k.Show();
        Capture(k, "13d-midi-bewerken-ptt");
        k.Close();
        w.Close();
    }

    [Fact]
    public void Themanamen_uniek()
    {
        var names = Theming.BoltThemes.All.Select(t => t.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.Equal("Amber", names[0]); // standaard
    }

    [AvaloniaFact]
    public void Schaal_150_procent()
    {
        var settings = Ft897();
        settings.UiScale = 1.5;
        var w = Open(settings, new RigState { Connected = true, FrequencyA = 7_074_000, Mode = "PKTUSB", StrengthDb = -6 });
        Assert.True(w.Width > 1000, $"breedte {w.Width}"); // 920 × 1,5 (begrensd door het scherm)
        Capture(w, "7-schaal-150");
        w.SetScale(0.8, resizeWindow: true);
        Capture(w, "8-schaal-80");
        w.Close();
    }

    [AvaloniaFact]
    public void Klein_venster_alles_in_beeld()
    {
        var settings = Ft897();
        settings.WindowWidth = 520;   // veel smaller dan de ontwerpmaat
        settings.WindowHeight = 330;
        var w = Open(settings, new RigState { Connected = true, FrequencyA = 14_074_000, Mode = "USB", StrengthDb = -6 });
        Capture(w, "9-klein-venster-520");
        w.Close();
    }

    [AvaloniaFact]
    public void Breed_laag_venster()
    {
        var settings = Ft897();
        settings.WindowWidth = 1400;
        settings.WindowHeight = 500;
        var w = Open(settings, new RigState { Connected = true, FrequencyA = 7_074_000, Mode = "LSB", StrengthDb = -18 });
        Capture(w, "10-breed-laag");
        w.Close();
    }

    [AvaloniaFact]
    public void Verbonden_via_tcp()
    {
        var settings = Ft897();
        settings.Link = RigLink.Tcp;
        settings.NetHost = "192.168.2.102";
        settings.NetPort = 5001;
        var w = Open(settings, new RigState { Connected = true, FrequencyA = 7_100_000, Mode = "LSB", StrengthDb = -24 });
        Capture(w, "11-verbonden-via-tcp");
        w.Close();

        var sw = new SettingsWindow(settings);
        sw.Show();
        Capture(sw, "11b-instellingen-tcp");
        sw.Close();
    }

    [AvaloniaTheory]
    [InlineData(0.87)]
    [InlineData(0.5)]
    [InlineData(1.6)]
    public void Instellingen_openen_bij_andere_schaal(double scale)
    {
        // Regressie: na het verkleinen van het hoofdvenster (schaal ≠ 100 %) opende het
        // instellingenvenster niet meer ("control already has a parent")
        var settings = Ft897();
        settings.UiScale = scale;
        var w = new SettingsWindow(settings);
        w.Show();
        Capture(w, $"6e-instellingen-schaal-{(int)(scale * 100)}");
        w.Close();
    }

    [AvaloniaFact]
    public void Instellingen()
    {
        var settings = Ft897();
        settings.Midi = new BoltCat.Core.Midi.MidiSettings
        {
            Device = "DJControl Starlight",
            Vfo = new(BoltCat.Core.Midi.MidiKind.ControlChange, 1, 16),
            Encoder = new(BoltCat.Core.Midi.EncoderMode.Offset, 65),
            Ptt = new(BoltCat.Core.Midi.MidiKind.NoteOn, 1, 48),
        };
        settings.Midi = settings.Midi.Clone(); // oude velden → koppelingen
        settings.Midi.Set(new BoltCat.Core.Midi.MidiMapping(BoltCat.Core.Midi.MidiAction.BandUp, new(BoltCat.Core.Midi.MidiKind.NoteOn, 1, 40)));
        settings.Midi.Set(new BoltCat.Core.Midi.MidiMapping(BoltCat.Core.Midi.MidiAction.BandDown, new(BoltCat.Core.Midi.MidiKind.NoteOn, 1, 41)));
        settings.Midi.Set(new BoltCat.Core.Midi.MidiMapping(BoltCat.Core.Midi.MidiAction.StepNext, new(BoltCat.Core.Midi.MidiKind.ControlChange, 1, 20)));
        var w = new SettingsWindow(settings);
        w.Show();

        // Wachten tot de radiolijst (rigctld -l) geladen is
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (!w.ModelsLoaded.IsCompleted && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(50);
        }
        w.SearchForTest("897");
        Capture(w, "6-instellingen-radio");
        w.SelectTab(1);
        Capture(w, "6b-instellingen-midi");
        w.SelectTab(2);
        Capture(w, "6d-instellingen-weergave");
        w.Close();
    }

    private static void BoltThemesApply(string name) =>
        Theming.BoltThemes.All.First(t => t.Name == name).Apply(Application.Current!);
}
