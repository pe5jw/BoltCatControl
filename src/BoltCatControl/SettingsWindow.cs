using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using BoltCat.Core;
using BoltCat.Core.Midi;
using BoltCatControl.Theming;

namespace BoltCatControl;

/// <summary>
/// Instellingen: welke radio (Hamlib model, zoeken op naam), COM poort, baudrate,
/// en geavanceerd (Hamlib cache, VFO-modus, automatisch verbinden).
/// Sluit met true als er opgeslagen is.
/// </summary>
public sealed class SettingsWindow : Window
{
    private static readonly string[] BaudRates = ["Hamlib standaard", "4800", "9600", "19200", "38400", "57600", "115200"];
    private static readonly (string Label, int? Ms)[] CacheChoices =
    [
        ("100 ms — snel (aanbevolen)", 100),
        ("200 ms", 200),
        ("500 ms", 500),
        ("1000 ms — Hamlib standaard", 1000),
        ("niet wijzigen", null),
    ];

    private readonly AppSettings _settings;
    private IReadOnlyList<RigModel> _models = [];
    private RigModel? _selected;

    private readonly TextBox _search;
    private readonly ListBox _results;
    private readonly TextBlock _selectedText;
    private readonly TextBlock _modelsStatus;
    private readonly ComboBox _port;
    private readonly RadioButton _linkSerial, _linkTcp;
    private readonly TextBox _netHost, _netPort;
    private readonly StackPanel _serialRows, _tcpRows;
    private readonly TabControl _tabs;
    private readonly Button _installHamlib;
    private readonly ComboBox _baud;
    private readonly ComboBox _cache;
    private readonly CheckBox _adaptive;
    private readonly CheckBox _vfoMode;
    private readonly CheckBox _autoConnect;
    private readonly ComboBox _scale;
    private static readonly double[] Scales = [0.5, 0.6, 0.75, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0];
    private readonly TextBlock _error;
    private readonly TaskCompletionSource _modelsLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Klaar met het laden van de radiolijst (voor de screenshot-test).</summary>
    public Task ModelsLoaded => _modelsLoaded.Task;

    /// <summary>Zoekterm invullen (voor de screenshot-test).</summary>
    public void SearchForTest(string text) => _search.Text = text;

    // MIDI: eigen paneel (geldt direct en wordt direct bewaard)
    private readonly MidiController? _midi;
    private readonly MidiPanel _midiPanel;

    public SettingsWindow(AppSettings settings, MidiController? midi = null)
    {
        _settings = settings;
        _midi = midi;
        _midiPanel = new MidiPanel(settings, midi);
        Title = "BoltCatControl — instellingen";
        Icon = AppIcon.Window();
        Width = 700;
        Height = 700;
        MinWidth = 480;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Themed(BackgroundProperty, BoltTheme.Keys.BgDeep);

        // ── Radio ─────────────────────────────────────────────────────────
        _search = new TextBox { Watermark = "Zoek je radio: ft-897d, ft-950, ic-7300, 1043 …" };
        _results = new ListBox { Height = 170, FontFamily = Ui.Mono, FontSize = 12, BorderThickness = new Thickness(1), CornerRadius = Ui.Radius }
            .Themed(ListBox.BackgroundProperty, BoltTheme.Keys.BgInput)
            .Themed(ListBox.BorderBrushProperty, BoltTheme.Keys.Border);
        _selectedText = Ui.MonoText(settings.RigModel > 0 ? $"{settings.RigModel}  {settings.RigName}" : "nog geen radio gekozen", 13, BoltTheme.Keys.Accent);
        _modelsStatus = new SelectableTextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap }.Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);
        _installHamlib = Ui.Button("Hamlib installeren", InstallHamlibAsync, small: true);
        _installHamlib.IsVisible = false;
        Ui.SetActive(_installHamlib, true);

        _search.TextChanged += (_, _) => Filter();
        _results.SelectionChanged += (_, _) =>
        {
            if (_results.SelectedItem is RigModel m)
            {
                _selected = m;
                _selectedText.Text = $"{m.Number}  {m.Manufacturer} {m.Model}";
                // FT-817/857/897 kunnen VFO B niet uitlezen zonder te wisselen
                if (IsFt8x7(m)) _vfoMode!.IsChecked = false;
            }
        };

        var radio = Ui.Panel(new StackPanel
        {
            Spacing = 6,
            Children = { Ui.SectionLabel("Radio"), _search, _results, _modelsStatus, _installHamlib, Labeled("Gekozen", _selectedText) },
        });

        // ── Verbinding ────────────────────────────────────────────────────
        _port = new ComboBox { MinWidth = 180 };
        var refresh = Ui.Button("Vernieuwen", () => { FillPorts(); return Task.CompletedTask; }, small: true);
        _baud = new ComboBox { MinWidth = 180, ItemsSource = BaudRates };
        _baud.SelectedItem = settings.Baud is { } b ? b.ToString(CultureInfo.InvariantCulture) : BaudRates[0];
        if (_baud.SelectedItem is null) _baud.SelectedIndex = 0;
        FillPorts();

        // COM-poort, of TCP: een seriële poort die via het netwerk wordt aangeboden
        _linkSerial = new RadioButton { Content = "COM-poort", GroupName = "link", IsChecked = settings.Link == RigLink.Serial }
            .Themed(RadioButton.ForegroundProperty, BoltTheme.Keys.Text);
        _linkTcp = new RadioButton { Content = "TCP (netwerk)", GroupName = "link", IsChecked = settings.Link == RigLink.Tcp }
            .Themed(RadioButton.ForegroundProperty, BoltTheme.Keys.Text);
        _netHost = new TextBox { MinWidth = 180, Watermark = "192.168.2.102", Text = settings.NetHost };
        _netPort = new TextBox
        {
            Width = 90, Watermark = "5001",
            Text = NetAddress.IsValidPort(settings.NetPort) ? settings.NetPort.ToString(CultureInfo.InvariantCulture) : "",
        };

        _serialRows = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Labeled("COM poort", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _port, refresh } }),
                Labeled("Baudrate", _baud),
                Hint("Baudrate = de CAT RATE in het menu van de radio."),
            },
        };
        _tcpRows = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Labeled("Adres", _netHost),
                Labeled("Poort", _netPort),
                Hint("Een seriële poort die via het netwerk wordt aangeboden, bijv. RadioBridge of ser2net (ruwe TCP, geen com0com nodig). " +
                     "De baudrate stel je in op de server, waar de radio aan de USB-kabel hangt."),
            },
        };
        _linkSerial.IsCheckedChanged += (_, _) => ShowLink();
        _linkTcp.IsCheckedChanged += (_, _) => ShowLink();
        ShowLink();

        var connection = Ui.Panel(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.SectionLabel("Verbinding"),
                Labeled("Via", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { _linkSerial, _linkTcp } }),
                _serialRows,
                _tcpRows,
            },
        });

        // ── Geavanceerd ───────────────────────────────────────────────────
        _cache = new ComboBox { MinWidth = 220, ItemsSource = CacheChoices.Select(c => c.Label).ToList() };
        _cache.SelectedIndex = Math.Max(0, Array.FindIndex(CacheChoices, c => c.Ms == settings.CacheMs));
        _adaptive = new CheckBox { Content = "Cache vanzelf verhogen als de radio het niet bijhoudt", IsChecked = settings.AdaptiveCache };
        _vfoMode = new CheckBox { Content = "VFO-modus (VFO B uitlezen) — niet voor FT-817/857/897", IsChecked = settings.VfoMode };
        _autoConnect = new CheckBox { Content = "Automatisch verbinden bij starten", IsChecked = settings.AutoConnect };
        foreach (var cb in new[] { _adaptive, _vfoMode, _autoConnect })
            cb.Themed(CheckBox.ForegroundProperty, BoltTheme.Keys.Text);

        // ── Weergave ──────────────────────────────────────────────────────
        _scale = new ComboBox { MinWidth = 120, ItemsSource = Scales.Select(x => $"{x:P0}").ToList() };
        // Schaal volgt de venstergrootte en kan dus "krom" zijn (bijv. 87 %): dichtstbijzijnde tonen
        _scale.SelectedIndex = Array.IndexOf(Scales, Scales.OrderBy(x => Math.Abs(x - settings.UiScale)).First());
        _scale.SelectionChanged += (_, _) =>
        {
            if (_scale.SelectedIndex >= 0) settings.UiScale = Scales[_scale.SelectedIndex];
        };
        var view = Ui.Panel(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.SectionLabel("Weergave"),
                Labeled("Schaal", _scale),
                Hint("Of sleep het venster groter/kleiner: alles schaalt mee. Ook Ctrl + / Ctrl − / Ctrl 0 of Ctrl + scrollwiel."),
            },
        });

        var advanced = Ui.Panel(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.SectionLabel("Geavanceerd"),
                Labeled("Hamlib cache", _cache),
                Hint("Lager = de frequentie volgt de VFO knop vlotter. Te laag voor de radio geeft timeouts."),
                _adaptive, _vfoMode, _autoConnect,
            },
        });

        // ── Knoppen ───────────────────────────────────────────────────────
        _error = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap }.Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.Tx);
        var cancel = Ui.Button("Annuleren", () => { Close(false); return Task.CompletedTask; }, minWidth: 100);
        var save = Ui.Button("Opslaan", () => { Save(); return Task.CompletedTask; }, minWidth: 120);
        Ui.SetActive(save, true);

        // Tabbladen; foutmelding en knoppen staan altijd onderaan in beeld
        _tabs = new TabControl { Margin = new Thickness(8, 6, 8, 0) };
        _tabs.Items.Add(Tab("Radio", radio, connection));
        _tabs.Items.Add(Tab("MIDI", _midiPanel));
        _tabs.Items.Add(Shortcuts.Supported ? Tab("Weergave", view, advanced, BuildShortcutsPanel()) : Tab("Weergave", view, advanced));
        UpdateMidiUi();

        var bottom = new StackPanel { Spacing = 8, Margin = new Thickness(14, 6, 14, 14), Children = { _error, Ui.Row([], [cancel, save]) } };
        DockPanel.SetDock(bottom, Dock.Bottom);
        var body = new DockPanel { Children = { bottom, _tabs } };

        // Instellingen in dezelfde schaal als het hoofdvenster. Let op: de inhoud pas
        // ná het inpakken aan het venster hangen (een control kan maar één ouder hebben).
        var s = Math.Clamp(settings.UiScale, 0.75, 2.0);
        if (Math.Abs(s - 1.0) > 0.001)
        {
            Content = new LayoutTransformControl { LayoutTransform = new ScaleTransform(s, s), Child = body };
            Width *= s;
            Height *= s;
        }
        else
        {
            Content = body;
        }

        Opened += async (_, _) => await LoadModelsAsync();
    }

    /// <summary>Tabblad kiezen (voor de screenshot-test).</summary>
    public void SelectTab(int index) => _tabs.SelectedIndex = index;

    /// <summary>Voor de screenshot-test: Bewerk-venster van een MIDI-commando.</summary>
    public MidiEditDialog EditDialogForTest(MidiAction action) => _midiPanel.EditDialogForTest(action);

    private static TabItem Tab(string header, params Control[] panels)
    {
        var stack = new StackPanel { Margin = new Thickness(6, 10, 6, 6), Spacing = 10 };
        foreach (var p in panels) stack.Children.Add(p);
        return new TabItem { Header = header, Content = new ScrollViewer { Content = stack } };
    }

    private static bool IsFt8x7(RigModel m) =>
        m.Manufacturer.Equals("Yaesu", StringComparison.OrdinalIgnoreCase) &&
        (m.Model.StartsWith("FT-817") || m.Model.StartsWith("FT-818") || m.Model.StartsWith("FT-857") || m.Model.StartsWith("FT-897"));

    private static Control Labeled(string label, Control control)
    {
        var l = new TextBlock { Text = label, Width = 110, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { l, control } };
    }

    private static TextBlock Hint(string text) =>
        new TextBlock { Text = text, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(118, -4, 0, 0) }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);

    // ── Snelkoppelingen ───────────────────────────────────────────────────

    private Control BuildShortcutsPanel()
    {
        var desktop = new CheckBox { Content = "Bureaublad", IsChecked = true }.Themed(CheckBox.ForegroundProperty, BoltTheme.Keys.Text);
        var menu = new CheckBox { Content = OperatingSystem.IsWindows() ? "Startmenu" : "Programmamenu", IsChecked = true }
            .Themed(CheckBox.ForegroundProperty, BoltTheme.Keys.Text);
        var status = new SelectableTextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap }.Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);
        Button? make = null;
        make = Ui.Button("Snelkoppeling maken", async () =>
        {
            make!.IsEnabled = false;
            status.Text = "Bezig…";
            var r = await Shortcuts.CreateAsync(desktop.IsChecked == true, menu.IsChecked == true);
            status.Text = r.Message;
            make.IsEnabled = true;
        }, small: true);

        return Ui.Panel(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.SectionLabel("Snelkoppelingen"),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { desktop, menu, make } },
                status,
                new TextBlock
                {
                    Text = "Start BoltCatControl voortaan vanaf het bureaublad of uit het menu. Verplaats je de map, maak de snelkoppeling dan opnieuw.",
                    FontSize = 11, TextWrapping = TextWrapping.Wrap,
                }.Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim),
            },
        });
    }

    private void ShowLink()
    {
        bool tcp = _linkTcp.IsChecked == true;
        _serialRows.IsVisible = !tcp;
        _tcpRows.IsVisible = tcp;
    }

    /// <summary>TCP kiezen en adres invullen (voor de screenshot-test).</summary>
    public void SetTcpForTest(string host, string port)
    {
        _linkTcp.IsChecked = true;
        _netHost.Text = host;
        _netPort.Text = port;
    }

    private void FillPorts()
    {
        var ports = new List<string>();
        try { ports.AddRange(System.IO.Ports.SerialPort.GetPortNames().Distinct().OrderBy(p => p, StringComparer.OrdinalIgnoreCase)); }
        catch (Exception) { /* geen seriële poorten op dit systeem */ }
        if (!string.IsNullOrWhiteSpace(_settings.SerialPort) && !ports.Contains(_settings.SerialPort))
            ports.Insert(0, _settings.SerialPort);
        _port.ItemsSource = ports;
        _port.SelectedItem = ports.Contains(_settings.SerialPort) ? _settings.SerialPort : ports.FirstOrDefault();
    }

    private async Task LoadModelsAsync()
    {
        try { await LoadModelsCoreAsync(); }
        finally { _modelsLoaded.TrySetResult(); }
    }

    private async Task LoadModelsCoreAsync()
    {
        var exe = RigctldProcess.FindExecutable(_settings.RigctldPath);
        if (exe is null)
        {
            var cmd = SystemSetup.HamlibInstallCommand();
            _modelsStatus.Text = OperatingSystem.IsWindows()
                ? "rigctld niet gevonden (map 'hamlib' naast BoltCatControl ontbreekt)"
                : $"rigctld (Hamlib) ontbreekt op dit systeem.{(cmd is null ? "" : $" Klik op Hamlib installeren, of voer zelf uit: {cmd.ShellText}")}";
            _installHamlib.IsVisible = OperatingSystem.IsLinux() && cmd is not null;
            return;
        }
        _installHamlib.IsVisible = false;
        _modelsStatus.Text = "Radio's laden…";
        try
        {
            _models = await RigctldProcess.ListModelsAsync(exe);
            _modelsStatus.Text = $"{_models.Count} radio's (Hamlib). Tip: 'Dummy' (1) om zonder radio te testen.";
            _selected = _models.FirstOrDefault(m => m.Number == _settings.RigModel);
            _search.Text = _selected is { } s ? s.Model : "";
            Filter();
        }
        catch (Exception ex)
        {
            _modelsStatus.Text = $"Kon de radiolijst niet laden: {ex.Message}";
        }
    }

    private async Task InstallHamlibAsync()
    {
        _installHamlib.IsEnabled = false;
        var result = await SystemSetup.InstallHamlibAsync(line => Dispatcher.UIThread.Post(() => _modelsStatus.Text = $"Installeren… {line}"));
        _installHamlib.IsEnabled = true;
        if (result.Success)
            await LoadModelsCoreAsync();
        else
            _modelsStatus.Text = result.ManualCommand is { } c ? $"{result.Message} {c}" : result.Message;
    }

    private void Filter()
    {
        var q = _search.Text ?? "";
        var list = q.Trim().Length == 0 ? _models : RigctldProcess.FindModels(_models, q);
        _results.ItemsSource = list.Take(300).ToList();
        if (_selected is { } s && list.Contains(s)) _results.SelectedItem = s;
    }

    private void Save()
    {
        var model = _selected;
        int number = model?.Number ?? _settings.RigModel; // niets gekozen: oude keuze behouden
        var port = _port.SelectedItem as string ?? "";
        bool tcp = _linkTcp.IsChecked == true;
        var host = (_netHost.Text ?? "").Trim();
        int netPort = 0;

        if (number <= 0) { _error.Text = "Kies eerst je radio in de lijst."; return; }
        if (number != 1 && tcp)
        {
            // "192.168.2.102:5001" in het adresveld geplakt mag ook
            if (NetAddress.TryParse(host, out var h, out var p)) { host = h; netPort = p; }
            else if (!int.TryParse((_netPort.Text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out netPort)
                     || !NetAddress.IsValidPort(netPort))
            { _error.Text = "Vul de TCP-poort van de server in (1–65535)."; return; }
            if (host.Length == 0 || host.Contains(' ')) { _error.Text = "Vul het adres (IP of naam) van de server in."; return; }
        }
        if (number != 1 && !tcp && string.IsNullOrWhiteSpace(port)) { _error.Text = "Kies de COM poort waar de CAT kabel aan zit."; return; }

        _settings.RigModel = number;
        if (model is not null) _settings.RigName = $"{model.Manufacturer} {model.Model}";
        _settings.Link = tcp ? RigLink.Tcp : RigLink.Serial;
        if (tcp && number != 1) { _settings.NetHost = host; _settings.NetPort = netPort; }
        _settings.SerialPort = number == 1 || NetAddress.TryParse(port, out _, out _) ? "" : port;
        _settings.Baud = int.TryParse(_baud.SelectedItem as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out var baud) ? baud : null;
        _settings.CacheMs = CacheChoices[Math.Max(0, _cache.SelectedIndex)].Ms;
        _settings.AdaptiveCache = _adaptive.IsChecked == true;
        _settings.VfoMode = _vfoMode.IsChecked == true;
        _settings.AutoConnect = _autoConnect.IsChecked == true;
        _settings.Midi = _midiPanel.Work.Clone();
        Close(true);
    }
}
