using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using BoltCat.Core.Midi;
using BoltCatControl.Theming;

namespace BoltCatControl;

/// <summary>
/// Een MIDI-toewijzing met de hand invullen of aanpassen: soort bediening (knop, encoder,
/// draaiknop/schuif), CC of noot, kanaal, nummer, en bij een encoder de codering.
/// </summary>
public sealed class MidiEditDialog : Window
{
    public sealed record Result(MidiControl Control, EncoderSettings? Encoder);

    /// <summary>Encoder-coderingen, zelfde lijst als in de MIDI-instellingen.</summary>
    public static readonly (string Label, EncoderSettings Enc)[] EncoderChoices =
    [
        ("rond 64 (63 / 65)", new(EncoderMode.Offset, 64)),
        ("rond 65 (64 / 66)", new(EncoderMode.Offset, 65)),
        ("1 / 127 (two's complement)", new(EncoderMode.TwosComplement)),
        ("1 / 65 (signed bit)", new(EncoderMode.SignedBit)),
    ];

    private static string TypeText(MidiControlType t) => t switch
    {
        MidiControlType.Encoder => "Encoder (eindeloos draaien)",
        MidiControlType.Knob    => "Draaiknop / schuif (0–127)",
        _                       => "Knop / toets",
    };

    private readonly MidiControlType[] _types;
    private readonly ComboBox _type, _kind, _encoder;
    private readonly NumericUpDown _channel, _number;
    private readonly CheckBox _invert;
    private readonly StackPanel _encoderRow;
    private readonly ZonesEditor _zones;
    private readonly TextBlock _error, _hint;

    public MidiEditDialog(string what, MidiControl? current, EncoderSettings? encoder,
        IReadOnlyList<MidiControlType> types, Func<MidiMessage?>? lastReceived = null)
    {
        Title = $"MIDI bewerken — {what}";
        Icon = AppIcon.Window();
        Width = 600;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Themed(BackgroundProperty, BoltTheme.Keys.BgDeep);

        _types = [.. types];
        var c = current ?? new MidiControl(MidiKind.ControlChange, 1, 0) { Type = _types[0] };

        _type = new ComboBox { MinWidth = 240, ItemsSource = _types.Select(TypeText).ToList() };
        _type.SelectedIndex = Math.Max(0, Array.IndexOf(_types, c.Type));
        _kind = new ComboBox { MinWidth = 240, ItemsSource = new[] { "CC (control change)", "Noot (note on/off)" } };
        _kind.SelectedIndex = c.Kind == MidiKind.ControlChange ? 0 : 1;
        _channel = Number(1, 16, c.Channel);
        _number = Number(0, 127, c.Number);

        var enc = encoder ?? new EncoderSettings();
        _encoder = new ComboBox { MinWidth = 240, ItemsSource = EncoderChoices.Select(x => x.Label).ToList() };
        _encoder.SelectedIndex = Math.Max(0, Array.FindIndex(EncoderChoices, x => x.Enc.SameCoding(enc)));
        _invert = new CheckBox { Content = "Richting omdraaien", IsChecked = enc.Invert }.Themed(CheckBox.ForegroundProperty, BoltTheme.Keys.Text);
        _zones = new ZonesEditor();
        _zones.Load(enc);
        _encoder.SelectionChanged += (_, _) => _zones.SetCoding(CurrentCoding());
        _invert.IsCheckedChanged += (_, _) => _zones.SetCoding(CurrentCoding());
        _encoderRow = new StackPanel { Spacing = 8, Children = { Labeled("Codering", _encoder), Labeled("", _invert), Labeled("Snelheid", _zones) } };

        _hint = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap }.Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);
        _error = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap }.Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.Tx);

        _type.SelectionChanged += (_, _) => Update();
        _kind.SelectionChanged += (_, _) => Update();

        var fromLast = Ui.Button("Laatst ontvangen overnemen", () =>
        {
            if (lastReceived?.Invoke() is { } m && m.Kind != MidiKind.Other)
            {
                _kind.SelectedIndex = m.Kind == MidiKind.ControlChange ? 0 : 1;
                _channel.Value = m.Channel;
                _number.Value = m.Number;
                _error.Text = "";
            }
            else _error.Text = "Nog niets ontvangen: beweeg eerst de knop op je controller.";
            return Task.CompletedTask;
        }, small: true);
        fromLast.IsVisible = lastReceived is not null;

        var cancel = Ui.Button("Annuleren", () => { Close(null); return Task.CompletedTask; }, minWidth: 100);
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
                            Ui.SectionLabel(what),
                            Labeled("Soort", _type),
                            Labeled("Bericht", _kind),
                            Labeled("Kanaal", _channel),
                            Labeled("Nummer", _number),
                            _encoderRow,
                            _hint,
                            fromLast,
                        },
                    }),
                    _error,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } },
                },
            },
        };
        Update();
    }

    private MidiControlType SelectedType => _types[Math.Max(0, _type.SelectedIndex)];

    private void Update()
    {
        var t = SelectedType;
        // Een encoder of draaiknop stuurt altijd CC
        if (t != MidiControlType.Button && _kind.SelectedIndex != 0) _kind.SelectedIndex = 0;
        _kind.IsEnabled = t == MidiControlType.Button;
        _encoderRow.IsVisible = t != MidiControlType.Button;      // 'omdraaien' bij encoder én draaiknop
        _encoderRow.Children[0].IsVisible = t == MidiControlType.Encoder; // codering alleen bij encoder
        _encoderRow.Children[2].IsVisible = t == MidiControlType.Encoder; // zones ook
        _hint.Text = t switch
        {
            MidiControlType.Encoder => "Eindeloze knop: elke klik stuurt een waarde voor links of rechts. Kijk in de monitor welke waarden je knop stuurt.",
            MidiControlType.Knob    => "Knop of schuif met een aanslag: stuurt 0–127. Het verschil tussen twee waarden is het aantal stappen.",
            _                       => "Knop of toets: indrukken = Note On, of CC met waarde 64 of hoger.",
        };
    }

    private void Save()
    {
        if (_channel.Value is not { } ch || ch < 1 || ch > 16) { _error.Text = "Kanaal moet 1–16 zijn."; return; }
        if (_number.Value is not { } nr || nr < 0 || nr > 127) { _error.Text = "Nummer moet 0–127 zijn."; return; }
        var t = SelectedType;
        var kind = t == MidiControlType.Button && _kind.SelectedIndex == 1 ? MidiKind.NoteOn : MidiKind.ControlChange;
        var control = new MidiControl(kind, (int)ch, (int)nr) { Type = t };
        EncoderSettings? enc = t switch
        {
            MidiControlType.Encoder => CurrentCoding() with { Zones = _zones.Zones, ZoneBasis = _zones.Basis },
            MidiControlType.Knob    => new EncoderSettings(Invert: _invert.IsChecked == true),
            _ => null,
        };
        Close(new Result(control, enc));
    }

    private EncoderSettings CurrentCoding() =>
        EncoderChoices[Math.Max(0, _encoder.SelectedIndex)].Enc with { Invert = _invert.IsChecked == true };

    // ── Hulp ──────────────────────────────────────────────────────────────

    /// <summary>Voor de screenshot-test: soort kiezen.</summary>
    public void SelectTypeForTest(MidiControlType t) => _type.SelectedIndex = Array.IndexOf(_types, t);

    private static NumericUpDown Number(int min, int max, int value) => new()
    {
        Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max),
        Increment = 1, FormatString = "0", Width = 140, ClipValueToMinMax = true,
    };

    private static Control Labeled(string label, Control control)
    {
        var l = new TextBlock { Text = label, Width = 90, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { l, control } };
    }
}
