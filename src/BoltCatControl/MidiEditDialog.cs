using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using BoltCat.Core.Midi;
using BoltCatControl.Theming;

namespace BoltCatControl;

/// <summary>
/// Eén koppeling bewerken (zoals 'BEWERK' in BoltSDR): commando, MIDI-signaal, type, en per type
/// de instellingen — knop: vasthouden/aan-uit; encoder: middenwaarde/codering, richting omkeren,
/// stapfactor, pulsen per stap, throttle en zones (afwijking → vermenigvuldiger).
/// </summary>
public sealed class MidiEditDialog : Window
{
    /// <summary>Encoder-coderingen.</summary>
    public static readonly (string Label, EncoderSettings Enc)[] EncoderChoices =
    [
        ("midden 64 (63 / 65)", new(EncoderMode.Offset, 64)),
        ("midden 65 (64 / 66)", new(EncoderMode.Offset, 65)),
        ("1 = rechts, 127 = links", new(EncoderMode.TwosComplement)),
        ("1 = rechts, 65 = links", new(EncoderMode.SignedBit)),
    ];

    private static readonly MidiControlType[] Types = [MidiControlType.Button, MidiControlType.Encoder, MidiControlType.Knob];
    private static string TypeText(MidiControlType t) => t switch
    {
        MidiControlType.Encoder => "Encoder (eindeloos draaien)",
        MidiControlType.Knob    => "Draaiknop / schuif (0–127)",
        _                       => "Knop",
    };

    private readonly MidiController? _midi;
    private readonly MidiAction[] _actions = [.. MidiActions.All];
    private readonly ComboBox _action, _type, _kind, _coding, _mode;
    private readonly NumericUpDown _channel, _number, _factor, _pulses, _throttle;
    private readonly CheckBox _reverse;
    private readonly Border _encoderPanel;
    private readonly StackPanel _buttonBox, _codingRow, _pulsesRow, _throttleRow, _zonesRows, _zonesBox;
    private readonly TextBlock _zonesText, _error, _learnText;
    private readonly List<(NumericUpDown UpTo, NumericUpDown Mult)> _zones = [];
    private bool _loading;

    public MidiEditDialog(MidiMapping mapping, MidiController? midi = null)
    {
        _midi = midi;
        Title = "MIDI — bewerk";
        Icon = AppIcon.Window();
        Width = 640;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Themed(BackgroundProperty, BoltTheme.Keys.BgDeep);

        _action = new ComboBox { MinWidth = 260, ItemsSource = _actions.Select(MidiActions.Label).ToList() };
        _type = new ComboBox { MinWidth = 260, ItemsSource = Types.Select(TypeText).ToList() };
        _kind = new ComboBox { MinWidth = 90, ItemsSource = new[] { "CC", "Noot" } };
        _channel = Number(1, 16, 1, 56);
        _number = Number(0, 127, 0, 56);
        _mode = new ComboBox { MinWidth = 260, ItemsSource = new[] { "Vasthouden = zenden (momentary)", "Druk aan / druk uit (toggle)" } };
        _coding = new ComboBox { MinWidth = 220, ItemsSource = EncoderChoices.Select(c => c.Label).ToList() };
        _reverse = new CheckBox { Content = "Richting omkeren" }.Themed(CheckBox.ForegroundProperty, BoltTheme.Keys.Text);
        _factor = Number(1, 100_000, 1000, 80);
        _pulses = Number(1, 64, 1, 56);
        _throttle = Number(0, 500, 20, 56);
        _zonesRows = new StackPanel { Spacing = 4 };
        _zonesText = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, FontFamily = Ui.Mono }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.Rx);
        _error = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap }.Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.Tx);
        _learnText = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxWidth = 360, VerticalAlignment = VerticalAlignment.Center }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.Rx);

        var relearn = Ui.Button("Opnieuw leren", () => { Relearn(); return Task.CompletedTask; }, small: true);
        relearn.IsVisible = midi is not null;

        _buttonBox = new StackPanel { Spacing = 8, Children = { Labeled("Modus", _mode) } };
        _codingRow = Labeled("Middenwaarde", _coding);
        _pulsesRow = Labeled("Pulsen per stap", _pulses, "1 = elke puls een stap, 3 = drie klikjes voor één stap");
        _throttleRow = Labeled("Throttle ms", _throttle, "20 = vloeiend, 50 = rustiger, 0 = direct");
        var addZone = Ui.Button("+ zone", () =>
        {
            int up = _zones.Count == 0 ? 12 : Math.Min(127, (int)(_zones[^1].UpTo.Value ?? 12) + 10);
            AddZone(new EncoderZone(up, 1));
            Changed();
            return Task.CompletedTask;
        }, small: true);
        _zonesBox = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Small("Zones: afwijking van het midden → vermenigvuldiger. Bij ×1 gelden de pulsen per stap. Geen zones: de afwijking zelf."),
                _zonesRows,
                addZone,
                _zonesText,
            },
        };
        _encoderPanel = Ui.Panel(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.SectionLabel("Encoder instellingen"),
                _codingRow,
                Labeled("", _reverse),
                Labeled("Stapfactor", _factor, "1000 = 1× de afstemstap, 500 = half, 2000 = dubbel"),
                _pulsesRow,
                _throttleRow,
                _zonesBox,
            },
        });

        var cancel = Ui.Button("Annuleren", () => { _midi?.CancelLearn(); Close(null); return Task.CompletedTask; }, minWidth: 100);
        var save = Ui.Button("Opslaan", () => { Save(); return Task.CompletedTask; }, minWidth: 100);
        Ui.SetActive(save, true);

        Content = new Border
        {
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    Ui.Panel(new StackPanel
                    {
                        Spacing = 8,
                        Children =
                        {
                            Ui.SectionLabel("Bewerk"),
                            Labeled("Commando", _action),
                            Labeled("MIDI signaal", new StackPanel
                            {
                                Orientation = Orientation.Horizontal, Spacing = 6,
                                Children = { _kind, Small("kanaal"), _channel, Small("nummer"), _number },
                            }),
                            Labeled("", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { relearn, _learnText } }),
                            Labeled("Type", _type),
                            _buttonBox,
                        },
                    }),
                    _encoderPanel,
                    _error,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } },
                },
            },
        };

        _action.SelectionChanged += (_, _) => Changed();
        _type.SelectionChanged += (_, _) => Changed();
        _kind.SelectionChanged += (_, _) => Changed();
        _coding.SelectionChanged += (_, _) => Changed();
        _reverse.IsCheckedChanged += (_, _) => Changed();
        if (midi is not null)
        {
            midi.LearnProgress += OnLearnProgress;
            midi.Learned += OnLearned;
            Closed += (_, _) =>
            {
                midi.LearnProgress -= OnLearnProgress;
                midi.Learned -= OnLearned;
            };
        }
        Load(mapping);
    }

    // ── Laden / opslaan ───────────────────────────────────────────────────

    private void Load(MidiMapping m)
    {
        _loading = true;
        _action.SelectedIndex = Math.Max(0, Array.IndexOf(_actions, m.Action));
        _type.SelectedIndex = Math.Max(0, Array.IndexOf(Types, m.Control.Type));
        _kind.SelectedIndex = m.Control.Kind == MidiKind.ControlChange ? 0 : 1;
        _channel.Value = m.Control.Channel;
        _number.Value = m.Control.Number;
        _mode.SelectedIndex = m.Toggle ? 1 : 0;
        _coding.SelectedIndex = Math.Max(0, Array.FindIndex(EncoderChoices, c => c.Enc.SameCoding(m.Encoder)));
        _reverse.IsChecked = m.Encoder.Invert;
        _factor.Value = m.StepFactor;
        _pulses.Value = m.PulsesPerStep;
        _throttle.Value = m.ThrottleMs;
        _zones.Clear();
        _zonesRows.Children.Clear();
        foreach (var z in (m.Encoder.Zones ?? []).OrderBy(z => z.UpTo)) AddZone(z);
        _loading = false;
        Changed();
    }

    private MidiAction SelectedAction => _actions[Math.Max(0, _action.SelectedIndex)];
    private MidiControlType SelectedType => Types[Math.Max(0, _type.SelectedIndex)];

    private EncoderSettings CurrentEncoder() =>
        EncoderChoices[Math.Max(0, _coding.SelectedIndex)].Enc with
        {
            Invert = _reverse.IsChecked == true,
            Zones = _zones.Count == 0 ? null : [.. _zones
                .Select(z => new EncoderZone((int)(z.UpTo.Value ?? 1), (int)(z.Mult.Value ?? 1)))
                .OrderBy(z => z.UpTo)],
        };

    private void Changed()
    {
        if (_loading) return;
        var t = SelectedType;
        var a = SelectedAction;
        // Een encoder of draaiknop stuurt altijd CC
        if (t != MidiControlType.Button && _kind.SelectedIndex != 0) _kind.SelectedIndex = 0;
        _kind.IsEnabled = t == MidiControlType.Button;
        _buttonBox.IsVisible = t == MidiControlType.Button && a == MidiAction.Ptt;
        _encoderPanel.IsVisible = t != MidiControlType.Button;
        _codingRow.IsVisible = t == MidiControlType.Encoder;
        _pulsesRow.IsVisible = t == MidiControlType.Encoder;
        _zonesBox.IsVisible = t == MidiControlType.Encoder;
        _throttleRow.IsVisible = a == MidiAction.Tune;
        _zonesText.Text = CurrentEncoder().DescribeZones();
    }

    private void AddZone(EncoderZone z)
    {
        var upTo = Number(1, 127, z.UpTo, 56);
        var mult = Number(1, 1000, z.Steps, 56);
        var entry = (upTo, mult);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var remove = Ui.Button("✕", () =>
        {
            _zones.Remove(entry);
            _zonesRows.Children.Remove(row);
            Changed();
            return Task.CompletedTask;
        }, small: true);
        row.Children.Add(Small("afwijking t/m"));
        row.Children.Add(upTo);
        row.Children.Add(Small("→ ×"));
        row.Children.Add(mult);
        row.Children.Add(remove);
        upTo.ValueChanged += (_, _) => Changed();
        mult.ValueChanged += (_, _) => Changed();
        _zones.Add(entry);
        _zonesRows.Children.Add(row);
    }

    private void Save()
    {
        if (_channel.Value is not { } ch || ch < 1 || ch > 16) { _error.Text = "Kanaal moet 1–16 zijn."; return; }
        if (_number.Value is not { } nr || nr < 0 || nr > 127) { _error.Text = "Nummer moet 0–127 zijn."; return; }
        var t = SelectedType;
        var kind = t == MidiControlType.Button && _kind.SelectedIndex == 1 ? MidiKind.NoteOn : MidiKind.ControlChange;
        var result = new MidiMapping(SelectedAction, new MidiControl(kind, (int)ch, (int)nr) { Type = t })
        {
            Toggle = _mode.SelectedIndex == 1,
            Encoder = CurrentEncoder(),
            StepFactor = (int)(_factor.Value ?? 1000),
            PulsesPerStep = (int)(_pulses.Value ?? 1),
            ThrottleMs = (int)(_throttle.Value ?? 0),
        };
        _midi?.CancelLearn();
        Close(result);
    }

    // ── Opnieuw leren (binnen het venster) ────────────────────────────────

    private void Relearn()
    {
        _error.Text = "";
        _midi?.StartLearn(SelectedAction);
    }

    private void OnLearnProgress(string text) => Dispatcher.UIThread.Post(() => _learnText.Text = text);

    private void OnLearned(MidiAction? action, MidiLearnResult? r, string message) => Dispatcher.UIThread.Post(() =>
    {
        _learnText.Text = message;
        if (r is not null) ApplyLearned(r);
    });

    /// <summary>Gevonden knop invullen (ook gebruikt als het venster na Leer opent).</summary>
    public void ApplyLearned(MidiLearnResult r)
    {
        _loading = true;
        _kind.SelectedIndex = r.Control.Kind == MidiKind.ControlChange ? 0 : 1;
        _channel.Value = r.Control.Channel;
        _number.Value = r.Control.Number;
        _type.SelectedIndex = Math.Max(0, Array.IndexOf(Types, r.Control.Type));
        if (r.Control.Type == MidiControlType.Encoder)
        {
            _coding.SelectedIndex = Math.Max(0, Array.FindIndex(EncoderChoices, c => c.Enc.SameCoding(r.Coding)));
            if (_zones.Count == 0) foreach (var z in MidiMapping.DefaultZones) AddZone(z);
        }
        _learnText.Text = $"Gevonden: {r.Text}";
        _loading = false;
        Changed();
    }

    /// <summary>Voor de screenshot-test.</summary>
    public void SelectTypeForTest(MidiControlType t) => _type.SelectedIndex = Array.IndexOf(Types, t);

    // ── Hulp ──────────────────────────────────────────────────────────────

    private static NumericUpDown Number(int min, int max, int value, double width) => new()
    {
        Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max),
        Increment = 1, FormatString = "0", Width = width, ClipValueToMinMax = true,
        ShowButtonSpinner = false, AllowSpin = true,
    };

    private static TextBlock Small(string text) =>
        new TextBlock { Text = text, FontSize = 11, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);

    private static StackPanel Labeled(string label, Control control, string? hint = null)
    {
        var l = new TextBlock { Text = label, Width = 120, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { l, control } };
        if (hint is not null)
        {
            var h = Small(hint);
            h.MaxWidth = 300;
            row.Children.Add(h);
        }
        return row;
    }
}
