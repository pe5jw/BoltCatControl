using System.Text.Json.Serialization;

namespace BoltCat.Core.Midi;

/// <summary>Hoe een draaiknop (relatieve encoder) links/rechts doorgeeft in een CC waarde.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EncoderMode>))]
public enum EncoderMode
{
    /// <summary>Rond een midden (meestal 64): 65 = +1, 63 = −1, 70 = +6 (snel draaien). Ook 64/66 (midden 65).</summary>
    Offset,
    /// <summary>1…63 = rechtsom, 127 = −1, 126 = −2, … (two's complement).</summary>
    TwosComplement,
    /// <summary>1…63 = rechtsom, 65 = −1, 66 = −2, … (signed bit).</summary>
    SignedBit,
}

/// <summary>
/// Snelheidszone: tot en met deze afstand van het midden (of deze grootte bij 1/127 en 1/65)
/// geeft één bericht <see cref="Steps"/> stappen. Encoders die bij sneller draaien verder van
/// het midden sturen (bijv. 66…127 rechtsom, 64…0 linksom) krijgen zo grotere sprongen.
/// </summary>
public sealed record EncoderZone(int UpTo, double Steps)
{
    /// <summary>"5", "1", of "0,5 (2 klikken = 1 stap)".</summary>
    public static string Format(double steps)
    {
        if (steps >= 1 || steps <= 0) return steps.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        var clicks = 1 / steps;
        var c = Math.Abs(clicks - Math.Round(clicks)) < 0.05 ? $"{Math.Round(clicks):0}" : clicks.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        return $"{steps.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} ({c} klikken = 1 stap)";
    }
}

/// <summary>Waarop de snelheidszones kijken.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ZoneBasis>))]
public enum ZoneBasis
{
    /// <summary>De waarde: de encoder stuurt verder van het midden als je sneller draait (bijv. 66…127).</summary>
    Value,
    /// <summary>
    /// Het tempo: de tijd tussen twee klikken (ms). Voor encoders die altijd hetzelfde sturen
    /// (bijv. alleen 63/65) en bij sneller draaien gewoon meer berichten.
    /// </summary>
    Tempo,
}

/// <summary>Decodering van een encoder. Center alleen voor <see cref="EncoderMode.Offset"/>.</summary>
public sealed record EncoderSettings(EncoderMode Mode = EncoderMode.Offset, double Center = 64, bool Invert = false)
{
    /// <summary>
    /// Snelheidszones, oplopend op <see cref="EncoderZone.UpTo"/>. Null = geen zones: dan is de
    /// afstand van het midden zelf het aantal stappen.
    /// </summary>
    public IReadOnlyList<EncoderZone>? Zones { get; init; }

    /// <summary>Standaard als je zones aanzet: afstand 1–24 = 1 stap, 25–54 = 2, verder = 5. Alles instelbaar.</summary>
    public static readonly IReadOnlyList<EncoderZone> DefaultZones =
        [new(24, 1), new(54, 2), new(127, 5)];

    public bool HasZones => Zones is { Count: > 0 };

    /// <summary>Zones op de waarde (standaard) of op het tempo (ms tussen klikken).</summary>
    public ZoneBasis ZoneBasis { get; init; } = ZoneBasis.Value;

    /// <summary>
    /// Standaard op tempo: tot 30 ms tussen klikken = 5 stappen, tot 80 ms = 1, langzamer = ½
    /// (2 klikken = 1 stap, voor fijn afstemmen met een grote knop).
    /// UpTo is hier milliseconden; de laatste zone geldt voor alles daarboven.
    /// </summary>
    public static readonly IReadOnlyList<EncoderZone> DefaultTempoZones =
        [new(30, 5), new(80, 1), new(100_000, 0.5)];

    public static IReadOnlyList<EncoderZone> DefaultsFor(ZoneBasis b) => b == ZoneBasis.Tempo ? DefaultTempoZones : DefaultZones;

    /// <summary>CC waarde → aantal stappen (positief = rechtsom/omhoog, 0 = niets), afgerond.</summary>
    public int Decode(int value) => Decode(value, null);

    public int Decode(int value, double? msSinceLast) =>
        (int)Math.Round(Amount(value, msSinceLast), MidpointRounding.AwayFromZero);

    /// <summary>
    /// Exact aantal stappen, ook een deel van een stap (zone met 0,5 = 2 klikken per stap).
    /// <paramref name="msSinceLast"/>: tijd sinds de vorige klik in dezelfde richting (null = onbekend
    /// of eerste klik), voor zones op tempo.
    /// </summary>
    public double Amount(int value, double? msSinceLast)
    {
        double d = Raw(value);
        if (d != 0 && ZoneBasis == ZoneBasis.Tempo && Zones is { Count: > 0 } tz)
        {
            // Elke klik telt (een encoder die 2 stuurt, blijft 2 klikken), maal de tempo-zone
            var ordered = tz.OrderBy(z => z.UpTo).ToList();
            var zone = msSinceLast is { } ms ? ordered.FirstOrDefault(z => ms <= z.UpTo) ?? ordered[^1] : ordered[^1];
            d *= zone.Steps;
        }
        else if (d != 0 && Zones is { Count: > 0 } zones)
        {
            int dist = (int)Math.Abs(d);
            var zone = zones.OrderBy(z => z.UpTo).FirstOrDefault(z => dist <= z.UpTo) ?? zones.MaxBy(z => z.UpTo)!;
            d = Math.Sign(d) * zone.Steps;
        }
        return Invert ? -d : d;
    }

    /// <summary>Afstand van het midden, met teken (zonder zones en zonder omdraaien).</summary>
    public int Raw(int value) => Mode switch
    {
        EncoderMode.TwosComplement => value == 0 ? 0 : value < 64 ? value : value - 128,
        EncoderMode.SignedBit      => value < 64 ? value : -(value - 64),
        _ => OffsetDelta(value),
    };

    /// <summary>Welke waarden in welke zone vallen, bijv. "rechtsom 66–89 → 1, 90–119 → 10, …".</summary>
    public string DescribeZones()
    {
        if (Zones is not { Count: > 0 } z0) return "";
        var zones = z0.OrderBy(z => z.UpTo).ToList();
        if (ZoneBasis == ZoneBasis.Tempo)
        {
            var parts = new List<string>();
            for (int i = 0; i < zones.Count; i++)
                parts.Add(i == zones.Count - 1
                    ? $"langzamer → {EncoderZone.Format(zones[i].Steps)}"
                    : $"tot {zones[i].UpTo} ms tussen klikken → {EncoderZone.Format(zones[i].Steps)}");
            return string.Join(", ", parts);
        }
        string Side(int sign)
        {
            var parts = new List<string>();
            for (int zi = 0; zi < zones.Count; zi++)
            {
                int lower = zi == 0 ? 1 : zones[zi - 1].UpTo + 1;
                var values = Enumerable.Range(0, 128)
                    .Where(v => Raw(v) is var r && Math.Sign(r) == sign && Math.Abs(r) >= lower && Math.Abs(r) <= zones[zi].UpTo)
                    .ToList();
                if (values.Count == 0) continue;
                // in draairichting: van dichtbij het midden naar ver weg
                int near = values.MinBy(v => Math.Abs(Raw(v))), far = values.MaxBy(v => Math.Abs(Raw(v)));
                var st = EncoderZone.Format(zones[zi].Steps);
                parts.Add(near == far ? $"{near} → {st}" : $"{near}–{far} → {st}");
            }
            return string.Join(", ", parts);
        }
        var right = Side(Invert ? -1 : 1);
        var left = Side(Invert ? 1 : -1);
        return $"rechtsom {right}\nlinksom {left}";
    }

    public bool SameCoding(EncoderSettings other) => Mode == other.Mode && Center.Equals(other.Center);

    // Record-gelijkheid met de inhoud van de zones (niet de lijst-referentie)
    public bool Equals(EncoderSettings? other) =>
        other is not null && Mode == other.Mode && Center.Equals(other.Center) && Invert == other.Invert
        && ZoneBasis == other.ZoneBasis && (Zones ?? []).SequenceEqual(other.Zones ?? []);

    public override int GetHashCode() => HashCode.Combine(Mode, Center, Invert, Zones?.Count ?? 0);

    private int OffsetDelta(int value)
    {
        double d = value - Center;
        if (Math.Abs(d) < 0.25) return 0;
        // Midden kan ook tussen twee waarden liggen (64/65): elke afwijking is minstens 1 stap
        return Math.Sign(d) * Math.Max(1, (int)Math.Round(Math.Abs(d), MidpointRounding.AwayFromZero));
    }

    public override string ToString()
    {
        var dir = (Invert ? ", richting omgedraaid" : "")
            + (Zones is { Count: > 0 } z
                ? ZoneBasis == ZoneBasis.Tempo
                    ? $", tempo-zones {string.Join("/", z.OrderByDescending(x => x.UpTo).Select(x => x.Steps.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)))}"
                    : $", zones {string.Join("/", z.OrderBy(x => x.UpTo).Select(x => x.Steps.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)))}"
                : "");
        return Mode switch
        {
            EncoderMode.TwosComplement => $"1 / 127 (two's complement){dir}",
            EncoderMode.SignedBit      => $"1 / 65 (signed bit){dir}",
            _ => Center % 1 == 0
                ? $"rond {Center:0} ({Center - 1:0} / {Center + 1:0}){dir}"
                : $"rond {Center:0.0} ({Math.Floor(Center):0} / {Math.Ceiling(Center):0}){dir}",
        };
    }
}

/// <summary>
/// Herkent het type encoder uit wat de knop stuurt bij rechtsom en linksom draaien.
///   63/65, 64/66, 58…70 (snelheid) → Offset met midden 64 of 65
///   1 / 127                       → TwosComplement
///   1 / 65                        → SignedBit
/// Linksom en rechtsom verwisseld → Invert.
/// </summary>
public static class EncoderLearner
{
    public sealed record Result(EncoderSettings? Settings, string Message);

    public static Result Infer(IReadOnlyCollection<int> right, IReadOnlyCollection<int> left)
    {
        if (right.Count == 0 || left.Count == 0)
            return new(null, "Te weinig gegevens: draai de knop een paar klikjes rechtsom én linksom.");

        static bool NearCenter(IEnumerable<int> v) => v.All(x => Math.Abs(x - 64) <= 24);

        if (NearCenter(right) && NearCenter(left))
        {
            if (right.Min() > left.Max())
                return Ok(new EncoderSettings(EncoderMode.Offset, (right.Min() + left.Max()) / 2.0));
            if (left.Min() > right.Max())
                return Ok(new EncoderSettings(EncoderMode.Offset, (left.Min() + right.Max()) / 2.0, Invert: true));
            return new(null, $"Rechtsom ({Range(right)}) en linksom ({Range(left)}) overlappen. " +
                             "Is dit een gewone draaiknop (0–127) in plaats van een eindeloze encoder?");
        }

        static bool Low(IEnumerable<int> v) => v.All(x => x is >= 1 and <= 63);
        static bool High(IEnumerable<int> v) => v.All(x => x >= 64);

        if (Low(right) && High(left))
            return Ok(new EncoderSettings(left.Average() >= 96 ? EncoderMode.TwosComplement : EncoderMode.SignedBit));
        if (Low(left) && High(right))
            return Ok(new EncoderSettings(right.Average() >= 96 ? EncoderMode.TwosComplement : EncoderMode.SignedBit, Invert: true));

        return new(null, $"Onbekend patroon: rechtsom {Range(right)}, linksom {Range(left)}.");

        static Result Ok(EncoderSettings s) => new(s, $"Herkend: {s}");
    }

    /// <summary>
    /// Een gewone draaiknop of schuif (absoluut, 0–127): rechtsom lopen de waarden op,
    /// linksom lopen ze af (of andersom).
    /// </summary>
    public static bool LooksAbsolute(IReadOnlyList<int> right, IReadOnlyList<int> left)
    {
        static double Trend(IReadOnlyList<int> v)
        {
            if (v.Count < 3) return 0;
            int up = 0, down = 0;
            for (int i = 1; i < v.Count; i++)
            {
                if (v[i] > v[i - 1]) up++;
                else if (v[i] < v[i - 1]) down++;
            }
            return (up - down) / (double)(v.Count - 1);
        }
        if (right.Distinct().Count() < 3 || left.Distinct().Count() < 3) return false;
        double r = Trend(right), l = Trend(left);
        return (r >= 0.6 && l <= -0.6) || (r <= -0.6 && l >= 0.6);
    }

    private static string Range(IEnumerable<int> v) => v.Min() == v.Max() ? $"{v.Min()}" : $"{v.Min()}–{v.Max()}";
}
