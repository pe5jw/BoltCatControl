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

        _up1 = Num(1, 62, 24); _up2 = Num(2, 63, 54);
        _s1 = Num(1, 1000, 1); _s2 = Num(1, 1000, 2); _s3 = Num(1, 1000, 5);
        _desc = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, FontFamily = Ui.Mono }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.Rx);

        _rows = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Row("Langzaam", "afwijking 1 t/m", _up1, _s1),
                Row("Sneller", "daarna t/m", _up2, _s2),
                Row("Snel", "daarboven", null, _s3),
                _desc,
            },
        };
        Children.Add(_on);
        Children.Add(_rows);

        _on.IsCheckedChanged += (_, _) => { _rows.IsVisible = _on.IsChecked == true; Raise(); };
        foreach (var n in new[] { _up1, _up2, _s1, _s2, _s3 }) n.ValueChanged += (_, _) => Raise();
        _rows.IsVisible = false;
    }

    /// <summary>Null = zones uit.</summary>
    public IReadOnlyList<EncoderZone>? Zones
    {
        get
        {
            if (_on.IsChecked != true) return null;
            int up1 = (int)(_up1.Value ?? 24);
            int up2 = Math.Max(up1 + 1, (int)(_up2.Value ?? 54));
            return [new(up1, (int)(_s1.Value ?? 1)), new(up2, (int)(_s2.Value ?? 2)), new(127, (int)(_s3.Value ?? 5))];
        }
    }

    /// <summary>Waarden overnemen uit de instellingen (zonder <see cref="Changed"/>).</summary>
    public void Load(EncoderSettings enc)
    {
        _loading = true;
        _coding = enc;
        var z = (enc.Zones is { Count: > 0 } zz ? zz : EncoderSettings.DefaultZones).OrderBy(x => x.UpTo).ToList();
        _on.IsChecked = enc.HasZones;
        _rows.IsVisible = enc.HasZones;
        _up1.Value = z[0].UpTo;
        _s1.Value = z[0].Steps;
        _up2.Value = z.Count > 1 ? z[1].UpTo : 54;
        _s2.Value = z.Count > 1 ? z[1].Steps : 2;
        _s3.Value = z[^1].Steps;
        _loading = false;
        Describe();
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
        _desc.Text = Zones is { } z ? (_coding with { Zones = z }).DescribeZones() : "";

    private static Control Row(string name, string text, NumericUpDown? upTo, NumericUpDown steps)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(Label(name, 62));
        row.Children.Add(Label(text, upTo is null ? 168 : 98));
        if (upTo is not null) row.Children.Add(upTo);
        row.Children.Add(Label("→", 12));
        row.Children.Add(steps);
        row.Children.Add(Label("stappen", 52));
        return row;
    }

    private static TextBlock Label(string text, double width) =>
        new TextBlock { Text = text, Width = width, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
            .Themed(TextBlock.ForegroundProperty, BoltTheme.Keys.TextDim);

    private static NumericUpDown Num(int min, int max, int value) => new()
    {
        Minimum = min, Maximum = max, Value = value, Increment = 1, FormatString = "0",
        Width = 64, ClipValueToMinMax = true,
        ShowButtonSpinner = false,   // smal; typen of scrollwiel werkt
        AllowSpin = true,
    };
}
