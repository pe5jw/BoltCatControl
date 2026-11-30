using System.Globalization;
using System.Text.RegularExpressions;

namespace BoltCat.Core;

/// <summary>
/// "host:poort" voor een seriële poort die via het netwerk wordt aangeboden (RadioBridge,
/// ser2net, …). Hamlib accepteert dat direct als <c>-r host:poort</c>: ruwe bytes over TCP.
/// </summary>
public static partial class NetAddress
{
    [GeneratedRegex(@"^\s*(?:\[(?<h6>[^\[\]]+)\]|(?<h>[^\s:/\\\[\]]+)):(?<p>\d{1,5})\s*$")]
    private static partial Regex Pattern();

    /// <summary>"192.168.2.102:5001", "radio.local:4001" of "[::1]:5001". Geen COM-poort of pad.</summary>
    public static bool TryParse(string? text, out string host, out int port)
    {
        host = "";
        port = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var m = Pattern().Match(text);
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups["p"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var p) || p is < 1 or > 65535)
            return false;
        host = m.Groups["h6"].Success ? m.Groups["h6"].Value : m.Groups["h"].Value;
        port = p;
        return true;
    }

    public static bool IsValidPort(int port) => port is >= 1 and <= 65535;

    /// <summary>Voor rigctld <c>-r</c>: IPv6 tussen haken.</summary>
    public static string Format(string host, int port)
    {
        host = host.Trim();
        return host.Contains(':') ? $"[{host}]:{port}" : $"{host}:{port}";
    }
}
