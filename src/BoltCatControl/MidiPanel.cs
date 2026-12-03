using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using BoltCat.Core.Midi;
using BoltCatControl.Theming;

namespace BoltCatControl;

/// <summary>
/// MIDI-tabblad zoals in BoltSDR: apparaat, profielen, export/import, één lijst commando's in
/// groepen (per regel Leer · Bewerk · ✕) en een monitor. Leer opent na het bewegen van een knop
/// meteen Bewerk met de gevonden knop. Wijzigingen gelden direct en worden direct bewaard.
/// </summary>
public sealed class MidiPanel : StackPanel
{
    private readonly AppSettings _settings;
    private readonly MidiController? _midi;
    private MidiSettings _work;

    private readonly ComboBox _device, _profile;
    private readonly TextBox _newProfile;
    private readonly StackPanel _newProfileRow;
    private readonly TextBlock _status, _monitor;
    private readonly Button _stopLearn, _deleteProfile;
    private readonly Dictionary<MidiAction, (TextBlock Type, TextBlock Text)> _rows = [];
    private readonly List<string> _lines = [];
    private MidiAction? _learnFor;
    private bool _updating, _deleteArmed;

    public MidiPanel(AppSettings settings, MidiController? midi)
    {
        _settings = settings;
        _midi = midi;
        _work = settings.Midi.Clone();
        Spacing = 10;

        // ── Apparaat ──────────────────────────────────────────────────────
        _device = new ComboBox { MinWidth = 260 };
        _device.SelectionChanged += (_, _) =>
        {
            if (_updating) return;
            _work.Device = _device.SelectedIndex <= 0 ? null : _device.SelectedItem as string;
            Apply();
        };
        var refresh = Ui.Button("Vernieuwen", () => { FillDevices(); return Task.CompletedTask; }, small: true);

        // ── Profielen + export/import ─────────────────────────────────────
        _profile = new ComboBox { MinWidth = 160 };
        _profile.SelectionChanged += (_, _) =>
        {
            if (_updating || _profile.SelectedItem is not string name || name == _work.ActiveProfile) return;
            _work.LoadProfile(name);
            Apply();
        };
        var saveProfile = Ui.Button("Opslaan", () => { _work.SaveProfile(_work.ActiveProfile); Apply(); Status($"Profiel '{_work.ActiveProfile}' opgeslagen"); return Task.CompletedTask; }, small: true);
        ToolTip.SetTip(saveProfile, "Huidige koppelingen in dit profiel bewaren");
        _newProfile = new TextBox { Width = 160, Watermark = "naam, bijv. DJControl" };
        _newProfileRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false,
            Children =
            {
                _newProfile,
                Ui.Button("OK", () =>
                {
                    var name = (_newProfile.Text ?? "").Trim();
                    if (name.Length == 0) return Task.CompletedTask;
                    _work.SaveProfile(name);
                    _newProfile.Text = "";
                    _newProfileRow!.IsVisible = false;
                    Apply();
                    Status($"Profiel '{name}' gemaakt met de huidige koppelingen");
                    return Task.CompletedTask;
                }, small: true),
            },
        };
        var newProfile = Ui.Button("Nieuw", () => { _newProfileRow.IsVisible = !_newProfileRow.IsVisible; return Task.CompletedTask; }, small: true);
        _deleteProfile = Ui.Button("Verwijder", DeleteProfileAsync, small: true);
        var export = Ui.Button("Export", ExportAsync, small: true);
        var import = Ui.Button("Import", ImportAsync, small: true);

        // ── Leren ─────────────────────────────────────────────────────────
        _status = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.Rx);
        _stopLearn = Ui.Button("Stop leren", () => { _midi?.CancelLearn(); _learnFor = null; Status(""); return Task.CompletedTask; }, small: true);
        _stopLearn.IsVisible = false;

        Children.Add(Ui.Panel(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.SectionLabel("MIDI"),
                Row("Apparaat", _device, refresh),
                Row("Profiel", _profile, saveProfile, newProfile, _deleteProfile),
                Row("", _newProfileRow),
                Row("Bestand", export, import),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _stopLearn, _status } },
            },
        }));

        // ── Commando's ────────────────────────────────────────────────────
        var list = new StackPanel { Spacing = 2 };
        list.Children.Add(Ui.SectionLabel("Commando mappings"));
        list.Children.Add(Dim("Klik op Leer en beweeg de knop op je controller: daarna opent Bewerk met de gevonden knop. " +
                              "Eén knop per commando, één commando per knop."));
        foreach (var (group, actions) in MidiActions.Groups)
        {
            var items = new StackPanel { Spacing = 2, IsVisible = group != "Band" };
            var header = new Button
            {
                Content = $"{(items.IsVisible ? "▾" : "▸")}  {group.ToUpperInvariant()}",
                FontSize = 11, FontWeight = FontWeight.SemiBold, Padding = new Thickness(6, 3),
                Margin = new Thickness(0, 8, 0, 2), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            }.Themed(Button.ForegroundProperty, BoltTheme.Keys.TextDim);
            header.Click += (_, _) =>
            {
                items.IsVisible = !items.IsVisible;
                header.Content = $"{(items.IsVisible ? "▾" : "▸")}  {group.ToUpperInvariant()}";
            };
            foreach (var a in actions) items.Children.Add(CommandRow(a));
            list.Children.Add(header);
            list.Children.Add(items);
        }
        Children.Add(Ui.Panel(list));

        // ── Monitor ───────────────────────────────────────────────────────
        _monitor = new TextBlock { FontFamily = Ui.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Text = "(nog niets ontvangen)" }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);
        var monitorBox = new Border { MaxHeight = 220, Child = new ScrollViewer { Content = _monitor }, IsVisible = false };
        var showMonitor = Ui.Button("Monitor tonen", () => Task.CompletedTask, small: true);
        showMonitor.Click += (_, _) =>
        {
            monitorBox.IsVisible = !monitorBox.IsVisible;
            showMonitor.Content = monitorBox.IsVisible ? "Monitor verbergen" : "Monitor tonen";
        };
        Children.Add(Ui.Panel(new StackPanel
        {
            Spacing = 6,
            Children = { Ui.SectionLabel("Monitor"), Dim("Toont live wat de controller stuurt (laatste 30)."), showMonitor, monitorBox },
        }));

        if (midi is not null)
        {
            // Alleen luisteren zolang het tabblad zichtbaar is (TabControl haakt de inhoud los bij wisselen)
            AttachedToVisualTree += (_, _) =>
            {
                midi.MessageReceived += OnMessage;
                midi.LearnProgress += OnLearnProgress;
                midi.Learned += OnLearned;
            };
            DetachedFromVisualTree += (_, _) =>
            {
                midi.MessageReceived -= OnMessage;
                midi.LearnProgress -= OnLearnProgress;
                midi.Learned -= OnLearned;
                if (_learnFor is not null) { midi.CancelLearn(); _learnFor = null; _stopLearn.IsVisible = false; }
            };
        }
        FillDevices();
        Refresh();
    }

    /// <summary>De huidige MIDI-instellingen (voor de Opslaan-knop van het venster).</summary>
    public MidiSettings Work => _work;

    // ── Lijst ─────────────────────────────────────────────────────────────

    private Control CommandRow(MidiAction action)
    {
        var label = new TextBlock { Text = MidiActions.Label(action), Width = 150, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.Text);
        var type = new TextBlock { Width = 62, FontSize = 10, VerticalAlignment = VerticalAlignment.Center }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);
        var text = Ui.MonoText("—", 11, BoltTheme.Keys.Accent);
        text.VerticalAlignment = VerticalAlignment.Center;
        text.TextWrapping = TextWrapping.Wrap;
        text.Width = 170;
        var learn = Ui.Button("Leer", () => { StartLearn(action); return Task.CompletedTask; }, small: true);
        var edit = Ui.Button("Bewerk", () => EditAsync(action, null), small: true);
        var clear = Ui.Button("✕", () => { _work.Remove(action); Apply(); return Task.CompletedTask; }, small: true);
        ToolTip.SetTip(clear, "Koppeling wissen");
        _rows[action] = (type, text);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { label, type, text, learn, edit, clear } };
    }

    private void Refresh()
    {
        _updating = true;
        var names = _work.ProfileNames;
        _profile.ItemsSource = names;
        _profile.SelectedItem = _work.ActiveProfile;
        _deleteProfile.IsEnabled = _work.ActiveProfile != MidiSettings.DefaultProfile;
        _updating = false;

        foreach (var (action, (type, text)) in _rows)
        {
            var m = _work.MappingFor(action);
            var t = m?.Control.Type ?? MidiActions.DefaultType(action);
            type.Text = t switch { MidiControlType.Encoder => "encoder", MidiControlType.Knob => "knob/slider", _ => "knop" };
            text.Text = m?.Describe() ?? "—";
        }
    }

    private void Apply()
    {
        // Geldt direct én wordt direct bewaard (ook als je het venster met het kruisje sluit)
        _settings.Midi = _work.Clone();
        _settings.Save();
        if (_midi is not null)
        {
            var error = _midi.Apply(_work);
            if (error is not null) Status(error);
        }
        Refresh();
    }

    private void FillDevices()
    {
        var names = new List<string> { "(geen)" };
        names.AddRange(MidiDevices.List());
        if (_work.Device is { } d && !names.Contains(d)) names.Add(d);
        _updating = true;
        _device.ItemsSource = names;
        _device.SelectedItem = _work.Device is { } dev && names.Contains(dev) ? dev : names[0];
        _updating = false;
    }

    // ── Leren en bewerken ─────────────────────────────────────────────────

    private void StartLearn(MidiAction action)
    {
        if (_midi is null || !_midi.IsOpen) { Status("Kies eerst een MIDI apparaat."); return; }
        _learnFor = action;
        _stopLearn.IsVisible = true;
        _midi.StartLearn(action);
    }

    private void OnLearnProgress(string text) => Dispatcher.UIThread.Post(() => { if (_learnFor is not null) Status(text); });

    private void OnLearned(MidiAction? action, MidiLearnResult? result, string message) => Dispatcher.UIThread.Post(async () =>
    {
        // Alleen leren dat vanuit deze lijst gestart is (Bewerk heeft zijn eigen 'opnieuw leren')
        if (_learnFor is not { } a || a != action) return;
        _learnFor = null;
        _stopLearn.IsVisible = false;
        Status(message);
        if (result is not null) await EditAsync(a, result);
    });

    /// <summary>Bewerk openen; met een leerresultaat is de gevonden knop al ingevuld.</summary>
    private async Task EditAsync(MidiAction action, MidiLearnResult? learned)
    {
        _midi?.CancelLearn();
        var current = _work.MappingFor(action)
            ?? MidiMapping.Create(action, new MidiControl(MidiKind.ControlChange, 1, 0) { Type = MidiActions.DefaultType(action) });
        var dialog = new MidiEditDialog(current, _midi);
        if (learned is not null) dialog.ApplyLearned(learned);
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var saved = await dialog.ShowDialog<MidiMapping?>(owner);
        if (saved is null) return;
        if (saved.Action != action) _work.Remove(action); // commando gewijzigd in Bewerk
        _work.Set(saved);
        Apply();
        Status($"{MidiActions.Label(saved.Action)}: {saved.Describe()}");
    }

    /// <summary>Voor de screenshot-test: Bewerk-venster voor een commando.</summary>
    public MidiEditDialog EditDialogForTest(MidiAction action) =>
        new(_work.MappingFor(action) ?? MidiMapping.Create(action, new MidiControl(MidiKind.ControlChange, 1, 0) { Type = MidiActions.DefaultType(action) }), _midi);

    // ── Profielen, export, import ─────────────────────────────────────────

    private async Task DeleteProfileAsync()
    {
        if (_work.ActiveProfile == MidiSettings.DefaultProfile) return;
        if (!_deleteArmed)
        {
            // Tweede klik binnen 3 s bevestigt
            _deleteArmed = true;
            _deleteProfile.Content = "Zeker?";
            await Task.Delay(3000);
            _deleteArmed = false;
            _deleteProfile.Content = "Verwijder";
            return;
        }
        var name = _work.ActiveProfile;
        _work.DeleteProfile(name);
        _deleteArmed = false;
        _deleteProfile.Content = "Verwijder";
        Apply();
        Status($"Profiel '{name}' verwijderd");
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private sealed record ExportFile(string App, string Profile, List<MidiMapping> Mappings);

    private async Task ExportAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp) return;
        var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "MIDI koppelingen exporteren",
            SuggestedFileName = $"boltcat-midi-{_work.ActiveProfile}.json",
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
        });
        if (file is null) return;
        await using var stream = await file.OpenWriteAsync();
        await JsonSerializer.SerializeAsync(stream, new ExportFile("BoltCatControl", _work.ActiveProfile, _work.Mappings), Json);
        Status($"Geëxporteerd: {file.Name}");
    }

    private async Task ImportAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp) return;
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "MIDI koppelingen importeren",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
        });
        if (files.Count == 0) return;
        try
        {
            await using var stream = await files[0].OpenReadAsync();
            var mappings = ReadMappings(await JsonDocument.ParseAsync(stream));
            foreach (var m in mappings) _work.Set(m);
            Apply();
            Status($"{mappings.Count} koppelingen geïmporteerd uit {files[0].Name}");
        }
        catch (Exception ex)
        {
            Status($"Importeren mislukt: {ex.Message}");
        }
    }

    /// <summary>Een export van BoltCatControl ({ Mappings: [...] }) of een losse lijst.</summary>
    public static List<MidiMapping> ReadMappings(JsonDocument doc)
    {
        var root = doc.RootElement;
        var arr = root.ValueKind == JsonValueKind.Array ? root
            : root.TryGetProperty("Mappings", out var m) || root.TryGetProperty("mappings", out m) ? m
            : throw new InvalidDataException("Geen koppelingen gevonden in dit bestand.");
        return arr.Deserialize<List<MidiMapping>>() ?? [];
    }

    // ── Monitor ───────────────────────────────────────────────────────────

    private void OnMessage(MidiMessage m) => Dispatcher.UIThread.Post(() =>
    {
        _lines.Insert(0, $"{DateTime.Now:HH:mm:ss.fff}  {m}");
        if (_lines.Count > 30) _lines.RemoveAt(_lines.Count - 1);
        _monitor.Text = string.Join(Environment.NewLine, _lines);
    });

    // ── Hulp ──────────────────────────────────────────────────────────────

    private void Status(string text) => _status.Text = text;

    private static TextBlock Dim(string text) =>
        new TextBlock { Text = text, FontSize = 11, TextWrapping = TextWrapping.Wrap }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);

    private static Control Row(string label, params Control[] controls)
    {
        var l = new TextBlock { Text = label, Width = 90, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(l);
        foreach (var c in controls) row.Children.Add(c);
        return row;
    }
}
