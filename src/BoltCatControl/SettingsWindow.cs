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
    private readonly Dictionary<MidiAction, TextBlock> _buttonTexts = [];
    private TextBlock _buttonsLearnText = null!, _buttonsLastMsg = null!;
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

    // MIDI: werkkopie, pas bij Opslaan definitief; bij Annuleren terug naar de oude
    private readonly MidiController? _midi;
    private MidiSettings _midiWork;
    private ComboBox _midiDevice = null!;
    private TextBlock _midiVfoText = null!, _midiPttText = null!, _midiLearnText = null!, _midiMonitor = null!;
    private ComboBox _midiEncoder = null!, _midiPttMode = null!;
    private CheckBox _midiInvert = null!;
    private ZonesEditor _midiZones = null!;
    private readonly List<string> _monitorLines = [];
    private bool _updatingMidiUi;

    private static readonly (string Label, EncoderSettings Enc)[] EncoderChoices = MidiEditDialog.EncoderChoices;
    private MidiMessage? _lastMidi;
    private long _monitorLast;

    public SettingsWindow(AppSettings settings, MidiController? midi = null)
    {
        _settings = settings;
        _midi = midi;
        _midiWork = settings.Midi.Clone();
        Title = "BoltCatControl — instellingen";
        Icon = AppIcon.Window();
        Width = 600;
        Height = 660;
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
        _tabs.Items.Add(Tab("MIDI", BuildMidiPanel()));
        _tabs.Items.Add(Tab("MIDI-knoppen", BuildButtonsPanel()));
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

    private static TabItem Tab(string header, params Control[] panels)
    {
        var stack = new StackPanel { Margin = new Thickness(6, 10, 6, 6), Spacing = 10 };
        foreach (var p in panels) stack.Children.Add(p);
        return new TabItem { Header = header, Content = new ScrollViewer { Content = stack } };
    }

    // ── MIDI-knoppen ──────────────────────────────────────────────────────

    private Control BuildButtonsPanel()
    {
        _buttonsLearnText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.Rx);
        _buttonsLastMsg = Ui.MonoText("Laatst ontvangen: —", 11, BoltTheme.Keys.TextDim);
        var intro = new TextBlock
        {
            Text = "Klik op Leer en druk op de knop van je controller, of vul hem in met Bewerk. Een knop doet maar één ding: " +
                   "geef je hem een nieuwe taak, dan verdwijnt de oude. Een encoder of draaiknop op 'omhoog' draait linksom 'omlaag'.",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
        }.Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);

        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(Ui.SectionLabel("MIDI-knoppen"));
        stack.Children.Add(intro);
        stack.Children.Add(_buttonsLastMsg);
        stack.Children.Add(_buttonsLearnText);

        foreach (var (group, actions) in MidiActions.Groups)
        {
            var header = Ui.SectionLabel(group);
            header.Margin = new Thickness(2, 12, 0, 2);
            stack.Children.Add(header);
            foreach (var a in actions)
            {
                var action = a;
                var label = new TextBlock { Text = MidiActions.Label(action), Width = 170, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
                    .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.Text);
                var learn = Ui.Button("Leer", () => { _midi?.LearnButton(action); return Task.CompletedTask; }, minWidth: 56, small: true);
                var edit = Ui.Button("Bewerk", () => EditButtonAsync(action), small: true);
                ToolTip.SetTip(edit, "Soort, CC/noot, kanaal en nummer met de hand aanpassen");
                var clear = Ui.Button("Wis", () => { _midiWork.ClearButton(action); ApplyMidiWork(); return Task.CompletedTask; }, small: true);
                ToolTip.SetTip(clear, "Toewijzing wissen");
                var text = Ui.MonoText("—", 12, BoltTheme.Keys.Accent);
                text.VerticalAlignment = VerticalAlignment.Center;
                text.TextWrapping = TextWrapping.Wrap;   // encoder + codering is lang
                text.MaxWidth = 200;
                _buttonTexts[action] = text;
                stack.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { label, learn, edit, clear, text } });
            }
        }
        return Ui.Panel(stack);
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

    // ── MIDI ──────────────────────────────────────────────────────────────

    private Control BuildMidiPanel()
    {
        _midiDevice = new ComboBox { MinWidth = 260 };
        var refresh = Ui.Button("Vernieuwen", () => { FillMidiDevices(); return Task.CompletedTask; }, small: true);
        FillMidiDevices();
        _midiDevice.SelectionChanged += (_, _) =>
        {
            if (_updatingMidiUi) return;
            _midiWork.Device = _midiDevice.SelectedIndex <= 0 ? null : _midiDevice.SelectedItem as string;
            ApplyMidiWork();
        };

        _midiVfoText = Ui.MonoText("", 12, BoltTheme.Keys.Accent);
        _midiVfoText.VerticalAlignment = VerticalAlignment.Center;
        _midiVfoText.TextWrapping = TextWrapping.Wrap;
        _midiVfoText.MaxWidth = 420;
        var learnVfo = Ui.Button("Leer VFO-knop", () => { _midi?.LearnVfo(); return Task.CompletedTask; }, small: true);
        var editVfo = Ui.Button("Bewerk", EditVfoAsync, small: true);
        var clearVfo = Ui.Button("Wis", () => { _midiWork.ClearVfo(); ApplyMidiWork(); return Task.CompletedTask; }, small: true);

        _midiEncoder = new ComboBox { MinWidth = 220, ItemsSource = EncoderChoices.Select(c => c.Label).ToList() };
        _midiEncoder.SelectionChanged += (_, _) =>
        {
            if (_updatingMidiUi || _midiEncoder.SelectedIndex < 0) return;
            _midiWork.Encoder = EncoderChoices[_midiEncoder.SelectedIndex].Enc with
            {
                Invert = _midiInvert.IsChecked == true,
                Zones = _midiWork.Encoder.Zones,   // zones blijven bij een andere codering
                ZoneBasis = _midiWork.Encoder.ZoneBasis,
            };
            ApplyMidiWork();
        };
        _midiInvert = new CheckBox { Content = "Richting omdraaien" }.Themed(CheckBox.ForegroundProperty, BoltTheme.Keys.Text);
        _midiZones = new ZonesEditor();
        _midiZones.Changed += () =>
        {
            if (_updatingMidiUi) return;
            _midiWork.Encoder = _midiWork.Encoder with { Zones = _midiZones.Zones, ZoneBasis = _midiZones.Basis };
            ApplyMidiWork();
        };
        _midiInvert.IsCheckedChanged += (_, _) =>
        {
            if (_updatingMidiUi) return;
            _midiWork.Encoder = _midiWork.Encoder with { Invert = _midiInvert.IsChecked == true };
            ApplyMidiWork();
        };

        _midiPttText = Ui.MonoText("", 12, BoltTheme.Keys.Accent);
        _midiPttText.VerticalAlignment = VerticalAlignment.Center;
        var learnPtt = Ui.Button("Leer PTT-knop", () => { _midi?.LearnPtt(); return Task.CompletedTask; }, small: true);
        var editPtt = Ui.Button("Bewerk", EditPttAsync, small: true);
        var clearPtt = Ui.Button("Wis", () => { _midiWork.ClearPtt(); ApplyMidiWork(); return Task.CompletedTask; }, small: true);
        _midiPttMode = new ComboBox { MinWidth = 220, ItemsSource = new[] { "Vasthouden = zenden", "Druk aan / druk uit" } };
        _midiPttMode.SelectionChanged += (_, _) =>
        {
            if (_updatingMidiUi) return;
            _midiWork.PttMode = _midiPttMode.SelectedIndex == 1 ? PttMode.Toggle : PttMode.Hold;
            ApplyMidiWork();
        };

        _midiLearnText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.Rx);

        _midiMonitor = Ui.MonoText("(nog niets ontvangen)", 11, BoltTheme.Keys.TextDim);
        var monitor = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = Ui.Radius,
            Padding = new Thickness(8, 6),
            MinHeight = 96,
            Width = 380,
            Child = _midiMonitor,
        }.Themed(Border.BackgroundProperty, BoltTheme.Keys.BgInput)
         .Themed(Border.BorderBrushProperty, BoltTheme.Keys.Border);

        if (_midi is not null)
        {
            _midi.MessageReceived += OnMidiMessage;
            _midi.EncoderDecoded += OnEncoderDecoded;
            _midi.LearnProgress += OnLearnProgress;
            _midi.LearnFinished += OnLearnFinished;
            Closed += (_, _) =>
            {
                _midi.MessageReceived -= OnMidiMessage;
                _midi.EncoderDecoded -= OnEncoderDecoded;
                _midi.LearnProgress -= OnLearnProgress;
                _midi.LearnFinished -= OnLearnFinished;
                _midi.CancelLearn();
            };
        }
        UpdateMidiUi();

        return Ui.Panel(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.SectionLabel("MIDI"),
                Labeled("Apparaat", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _midiDevice, refresh } }),
                Labeled("VFO-knop", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { learnVfo, editVfo, clearVfo } }),
                Labeled("", _midiVfoText),
                Labeled("Encoder", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _midiEncoder, _midiInvert } }),
                Hint("Elke klik = de stap uit het hoofdvenster (10 Hz / 100 Hz / 1 kHz). Stuurt je encoder bij sneller draaien " +
                     "andere waarden (zie monitor), kies zones 'op waarde'; stuurt hij altijd hetzelfde (bijv. 63/65), kies 'op tempo'."),
                Labeled("Snelheid", _midiZones),
                Labeled("PTT-knop", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { learnPtt, editPtt, clearPtt } }),
                Labeled("", _midiPttText),
                Labeled("PTT", _midiPttMode),
                _midiLearnText,
                Labeled("Monitor", monitor),
                Hint("Toont live wat de controller stuurt, handig om te zien welke waarden een knop geeft."),
            },
        });
    }

    private void FillMidiDevices()
    {
        var names = new List<string> { "(geen)" };
        names.AddRange(MidiDevices.List());
        if (_midiWork.Device is { } d && !names.Contains(d)) names.Add(d);
        _updatingMidiUi = true;
        _midiDevice.ItemsSource = names;
        _midiDevice.SelectedItem = _midiWork.Device is { } dev && names.Contains(dev) ? dev : names[0];
        _updatingMidiUi = false;
    }

    private void ApplyMidiWork()
    {
        // MIDI geldt direct én wordt direct bewaard: geleerde knoppen gaan nooit meer
        // verloren als je het venster met het kruisje sluit
        _settings.Midi = _midiWork.Clone();
        _settings.Save();
        if (_midi is null) return;
        var error = _midi.Apply(_midiWork);
        _midiLearnText.Text = error ?? (_midi.IsOpen ? $"Verbonden met {_midi.OpenDevice}" : "");
        UpdateMidiUi();
    }

    // ── Bewerken ──────────────────────────────────────────────────────────

    private async Task<MidiEditDialog.Result?> EditAsync(string what, MidiControl? current, EncoderSettings? enc, params MidiControlType[] types)
    {
        _midi?.CancelLearn();
        var dialog = new MidiEditDialog(what, current, enc, types, () => _lastMidi);
        return await dialog.ShowDialog<MidiEditDialog.Result?>(this);
    }

    private async Task EditVfoAsync()
    {
        var r = await EditAsync("VFO-knop", _midiWork.Vfo, _midiWork.Encoder, MidiControlType.Encoder, MidiControlType.Knob);
        if (r is null) return;
        _midiWork.SetVfo(r.Control, r.Encoder ?? new EncoderSettings());
        ApplyMidiWork();
    }

    private async Task EditPttAsync()
    {
        var r = await EditAsync("PTT-knop", _midiWork.Ptt, null, MidiControlType.Button);
        if (r is null) return;
        _midiWork.SetPtt(r.Control);
        ApplyMidiWork();
    }

    private async Task EditButtonAsync(MidiAction action)
    {
        var entry = _midiWork.EntryFor(action);
        var r = await EditAsync(MidiActions.Label(action), entry?.Control, entry?.Encoder,
            MidiControlType.Button, MidiControlType.Encoder, MidiControlType.Knob);
        if (r is null) return;
        _midiWork.SetButton(action, r.Control, r.Encoder);
        ApplyMidiWork();
    }

    /// <summary>Voor de screenshot-test.</summary>
    public MidiEditDialog EditDialogForTest(MidiAction action)
    {
        var entry = _midiWork.EntryFor(action);
        return new MidiEditDialog(MidiActions.Label(action), entry?.Control, entry?.Encoder,
            [MidiControlType.Button, MidiControlType.Encoder, MidiControlType.Knob], () => _lastMidi);
    }

    private void UpdateMidiUi()
    {
        _updatingMidiUi = true;
        _midiVfoText.Text = _midiWork.Vfo is { } v
            ? v.Type == MidiControlType.Knob ? $"{v}{(_midiWork.Encoder.Invert ? "  ·  richting omgedraaid" : "")}" : $"{v}  ·  {_midiWork.Encoder}"
            : "nog niet ingesteld — klik op Leer VFO-knop of Bewerk";
        _midiPttText.Text = _midiWork.Ptt is { } p ? p.ToString() : "nog niet ingesteld — klik op Leer PTT-knop of Bewerk";
        _midiEncoder.IsEnabled = _midiWork.Vfo?.Type != MidiControlType.Knob;
        _midiEncoder.SelectedIndex = Array.FindIndex(EncoderChoices, c => c.Enc.SameCoding(_midiWork.Encoder));
        _midiZones.IsVisible = _midiWork.Vfo?.Type != MidiControlType.Knob;
        _midiZones.Load(_midiWork.Encoder);
        _midiInvert.IsChecked = _midiWork.Encoder.Invert;
        _midiPttMode.SelectedIndex = _midiWork.PttMode == PttMode.Toggle ? 1 : 0;
        foreach (var (action, text) in _buttonTexts)
            text.Text = _midiWork.EntryFor(action) is { } e
                ? e.Control.Type == MidiControlType.Encoder && e.Encoder is { } en ? $"{e.Control}  ·  {en}" : e.Control.ToString()
                : "—";
        _updatingMidiUi = false;
    }

    private void OnMidiMessage(MidiMessage m) => Dispatcher.UIThread.Post(() =>
    {
        _lastMidi = m;
        _buttonsLastMsg.Text = $"Laatst ontvangen: {m}";
        // Tijd sinds het vorige bericht: handig om de tempo-zones in te stellen
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var gap = _monitorLast == 0 ? "" : $"+{System.Diagnostics.Stopwatch.GetElapsedTime(_monitorLast, now).TotalMilliseconds,5:0} ms  ";
        _monitorLast = now;
        _monitorLines.Add($"{DateTime.Now:HH:mm:ss.fff}  {gap}{m}");
        while (_monitorLines.Count > 6) _monitorLines.RemoveAt(0);
        _midiMonitor.Text = string.Join(Environment.NewLine, _monitorLines);
    });

    /// <summary>Achter de monitorregel: wat de encoder ervan maakte (zone, stappen).</summary>
    private void OnEncoderDecoded(MidiControl c, double? ms, double amount, int steps) => Dispatcher.UIThread.Post(() =>
    {
        if (_monitorLines.Count == 0) return;
        var a = amount.ToString("+0.##;-0.##", System.Globalization.CultureInfo.InvariantCulture);
        var sent = steps == 0 ? "wacht" : $"{steps:+0;-0} stap";
        var t = ms is { } x ? $"{x:0} ms, " : "";
        _monitorLines[^1] += $"  → {a} ({t}{sent})";
        _midiMonitor.Text = string.Join(Environment.NewLine, _monitorLines);
    });

    private void OnLearnProgress(string text) => Dispatcher.UIThread.Post(() =>
    {
        _midiLearnText.Text = text;
        _buttonsLearnText.Text = text;
    });

    private void OnLearnFinished(MidiSettings? learned, string message) => Dispatcher.UIThread.Post(() =>
    {
        _midiLearnText.Text = message;
        _buttonsLearnText.Text = message;
        if (learned is null) return;
        learned.Device = _midiWork.Device;
        _midiWork = learned;
        ApplyMidiWork();
        _midiLearnText.Text = message;
        _buttonsLearnText.Text = message;
    });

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
        _settings.Midi = _midiWork.Clone();
        Close(true);
    }
}
