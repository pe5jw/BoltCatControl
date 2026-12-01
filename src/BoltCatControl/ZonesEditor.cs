using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using BoltCat.Core.Midi;
using BoltCatControl.Theming;

namespace BoltCatControl;

/// <summary>
/// Snelheidszones voor een encoder die verder van het midden stuurt naarmate je sneller draait
/// (bijv. 66…127 rechtsom, 64…0 linksom). Drie zones; grenzen en stappen instelbaar.
/// </summary>
public sealed class ZonesEditor : StackPanel
{
    private readonly CheckBox _on;
    private readonly ComboBox _basis;
    private readonly TextBlock _n1, _n2, _n3, _t1, _t2, _t3;
    private readonly NumericUpDown _up1, _up2, _s1, _s2, _s3;
    private readonly StackPanel _rows;
    private readonly TextBlock _desc;
    private EncoderSettings _coding = new();
    private bool _loading;

    /// <summary>De gebruiker heeft iets veranderd.</summary>
    public event Action? Changed;

    public ZonesEditor()
    {
        Spacing = 6;
        _on = new CheckBox { Content = "Snelheidszones: sneller draaien = grotere stap" }
            .Themed(CheckBox.ForegroundProperty, BoltTheme.Keys.Text);

        _basis = new ComboBox
        {
            MinWidth = 300,
            ItemsSource = new[] { "op waarde: encoder stuurt verder van het midden", "op tempo: tijd tussen klikken" },
            SelectedIndex = 0,
        };
        _up1 = Num(1, 62, 24); _up2 = Num(2, 63, 54);
        _s1 = Steps(1); _s2 = Steps(2); _s3 = Steps(5);
        _desc = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, FontFamily = Ui.Mono }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.Rx);
        (_n1, _t1) = (Label("", 62), Label("", 98));
        (_n2, _t2) = (Label("", 62), Label("", 98));
        (_n3, _t3) = (Label("", 62), Label("", 168));

        _rows = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _basis,
                Row(_n1, _t1, _up1, _s1),
                Row(_n2, _t2, _up2, _s2),
                Row(_n3, _t3, null, _s3),
                _desc,
            },
        };
        Children.Add(_on);
        Children.Add(_rows);

        _on.IsCheckedChanged += (_, _) => { _rows.IsVisible = _on.IsChecked == true; Raise(); };
        foreach (var n in new[] { _up1, _up2, _s1, _s2, _s3 }) n.ValueChanged += (_, _) => Raise();
        _basis.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            // Andere basis: met de standaardwaarden daarvan beginnen
            Fill(EncoderSettings.DefaultsFor(Basis));
            Raise();
        };
        _rows.IsVisible = false;
        Relabel();
    }

    public ZoneBasis Basis => _basis.SelectedIndex == 1 ? ZoneBasis.Tempo : ZoneBasis.Value;

    /// <summary>Null = zones uit.</summary>
    public IReadOnlyList<EncoderZone>? Zones
    {
        get
        {
            if (_on.IsChecked != true) return null;
            int up1 = (int)(_up1.Value ?? 1);
            int up2 = Math.Max(up1 + 1, (int)(_up2.Value ?? 2));
            int last = Basis == ZoneBasis.Tempo ? 100_000 : 127;
            return [new(up1, (double)(_s1.Value ?? 1)), new(up2, (double)(_s2.Value ?? 1)), new(last, (double)(_s3.Value ?? 1))];
        }
    }

    /// <summary>Waarden overnemen uit de instellingen (zonder <see cref="Changed"/>).</summary>
    public void Load(EncoderSettings enc)
    {
        _loading = true;
        _coding = enc;
        _basis.SelectedIndex = enc.ZoneBasis == ZoneBasis.Tempo ? 1 : 0;
        _on.IsChecked = enc.HasZones;
        _rows.IsVisible = enc.HasZones;
        Fill(enc.Zones is { Count: > 0 } zz ? zz : EncoderSettings.DefaultsFor(enc.ZoneBasis));
        _loading = false;
        Describe();
    }

    private void Fill(IReadOnlyList<EncoderZone> zones)
    {
        bool was = _loading;
        _loading = true;
        Relabel();
        var z = zones.OrderBy(x => x.UpTo).ToList();
        _up1.Value = z[0].UpTo;
        _s1.Value = (decimal)z[0].Steps;
        _up2.Value = z.Count > 2 ? z[1].UpTo : z[0].UpTo + 1;
        _s2.Value = (decimal)(z.Count > 2 ? z[1].Steps : z[0].Steps);
        _s3.Value = (decimal)z[^1].Steps;
        _loading = was;
    }

    private void Relabel()
    {
        bool tempo = Basis == ZoneBasis.Tempo;
        // Op tempo: grens in ms tussen klikken (kort = snel); op waarde: afwijking van het midden
        _up1.Maximum = tempo ? 2000 : 62;
        _up2.Maximum = tempo ? 2000 : 63;
        (_n1.Text, _t1.Text) = tempo ? ("Snel", "tot ms") : ("Langzaam", "afwijking 1 t/m");
        (_n2.Text, _t2.Text) = tempo ? ("Sneller", "tot ms") : ("Sneller", "daarna t/m");
        (_n3.Text, _t3.Text) = tempo ? ("Langzaam", "langzamer") : ("Snel", "daarboven");
    }

    /// <summary>Codering (midden, soort) veranderd: uitleg welke waarden in welke zone vallen bijwerken.</summary>
    public void SetCoding(EncoderSettings enc)
    {
        _coding = enc;
        Describe();
    }

    private void Raise()
    {
        Describe();
        if (!_loading) Changed?.Invoke();
    }

    private void Describe() =>
        _desc.Text = Zones is { } z ? (_coding with { Zones = z, ZoneBasis = Basis }).DescribeZones() : "";

    private static Control Row(TextBlock name, TextBlock text, NumericUpDown? upTo, NumericUpDown steps)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { name, text } };
        if (upTo is not null) row.Children.Add(upTo);
        row.Children.Add(Label("→", 12));
        row.Children.Add(steps);
        row.Children.Add(Label("stap per klik", 80));
        return row;
    }

    private static TextBlock Label(string text, double width) =>
        new TextBlock { Text = text, Width = width, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);

    /// <summary>Stappen per klik: 0,5 = 2 klikken per stap, 0,2 = 5 klikken per stap.</summary>
    private static NumericUpDown Steps(double value) => new()
    {
        Minimum = 0.05m, Maximum = 1000, Value = (decimal)value, Increment = 0.5m, FormatString = "0.##",
        Width = 64, ClipValueToMinMax = true, ShowButtonSpinner = false, AllowSpin = true,
    };

    private static NumericUpDown Num(int min, int max, int value) => new()
    {
        Minimum = min, Maximum = max, Value = value, Increment = 1, FormatString = "0",
        Width = 64, ClipValueToMinMax = true,
        ShowButtonSpinner = false,   // smal; typen of scrollwiel werkt
        AllowSpin = true,
    };
}
