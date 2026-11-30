using System.Diagnostics;
using System.Text;

namespace BoltCatControl;

/// <summary>
/// Snelkoppelingen naar BoltCatControl, zodat de app uit de zip niet steeds via de map
/// gestart hoeft te worden.
///   Windows: .lnk op het bureaublad en in het Startmenu
///   Linux  : .desktop in het programmamenu (~/.local/share/applications) en op het bureaublad
/// </summary>
public static class Shortcuts
{
    public const string AppName = "BoltCatControl";
    private const string DesktopFile = "boltcatcontrol.desktop";

    public sealed record Result(bool Success, string Message, IReadOnlyList<string> Files);

    public static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    /// <summary>Het pad van de draaiende BoltCatControl (single-file exe).</summary>
    public static string? ExePath => Environment.ProcessPath is { } p && Path.GetFileNameWithoutExtension(p)
        .Equals(AppName, StringComparison.OrdinalIgnoreCase) ? p : null;

    public static async Task<Result> CreateAsync(bool desktop, bool menu)
    {
        if (!desktop && !menu) return new(false, "Kies bureaublad en/of menu.", []);
        if (ExePath is not { } exe)
            return new(false, "Alleen mogelijk vanuit BoltCatControl zelf (niet vanuit een test of 'dotnet run').", []);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var dirs = new List<string>();
                if (desktop) dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
                if (menu) dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.Programs));
                return await CreateWindowsAsync(exe, dirs);
            }
            if (OperatingSystem.IsLinux())
            {
                var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x
                    ? x : Path.Combine(Home, ".local", "share");
                return await CreateLinuxAsync(exe, dataHome, menu, desktop ? await LinuxDesktopDirAsync() : null);
            }
            return new(false, "Snelkoppelingen worden op dit systeem niet ondersteund.", []);
        }
        catch (Exception ex)
        {
            return new(false, $"Snelkoppeling maken mislukt: {ex.Message}", []);
        }
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // ── Windows ───────────────────────────────────────────────────────────

    /// <summary>Een .lnk per map, via WScript.Shell in PowerShell (geen COM-interop nodig in de app).</summary>
    public static async Task<Result> CreateWindowsAsync(string exe, IReadOnlyList<string> dirs)
    {
        var files = dirs.Where(d => d.Length > 0).Select(d => Path.Combine(d, AppName + ".lnk")).ToList();
        if (files.Count == 0) return new(false, "Geen map voor de snelkoppeling gevonden.", []);

        var sb = new StringBuilder("$ErrorActionPreference='Stop'; $w = New-Object -ComObject WScript.Shell;");
        foreach (var lnk in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lnk)!);
            sb.Append($" $s = $w.CreateShortcut({Ps(lnk)}); $s.TargetPath = {Ps(exe)};")
              .Append($" $s.WorkingDirectory = {Ps(Path.GetDirectoryName(exe)!)}; $s.IconLocation = {Ps(exe + ",0")};")
              .Append(" $s.Description = 'BoltCatControl - CAT control'; $s.Save();");
        }

        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true,
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
                     Convert.ToBase64String(Encoding.Unicode.GetBytes(sb.ToString())) })
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("powershell.exe start niet");
        var err = p.StandardError.ReadToEndAsync();
        await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        var made = files.Where(File.Exists).ToList();
        if (p.ExitCode != 0 || made.Count != files.Count)
            return new(false, $"Snelkoppeling maken mislukt: {(await err).Trim()}", made);
        return new(true, Done(made), made);
    }

    /// <summary>PowerShell-string tussen enkele aanhalingstekens.</summary>
    private static string Ps(string s) => "'" + s.Replace("'", "''") + "'";

    // ── Linux ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Icoon naar ~/.local/share/icons, .desktop naar ~/.local/share/applications
    /// (programmamenu) en eventueel een kopie op het bureaublad.
    /// </summary>
    public static async Task<Result> CreateLinuxAsync(string exe, string dataHome, bool menu, string? desktopDir)
    {
        var icon = Path.Combine(dataHome, "icons", "hicolor", "256x256", "apps", "boltcatcontrol.png");
        AppIcon.WritePng(icon);
        var entry = DesktopEntry(exe, icon);
        var files = new List<string>();

        if (menu)
        {
            var apps = Path.Combine(dataHome, "applications");
            Directory.CreateDirectory(apps);
            var f = Path.Combine(apps, DesktopFile);
            await File.WriteAllTextAsync(f, entry);
            MakeExecutable(f);
            files.Add(f);
            await RunQuietAsync("update-desktop-database", apps);
        }
        if (desktopDir is not null)
        {
            Directory.CreateDirectory(desktopDir);
            var f = Path.Combine(desktopDir, DesktopFile);
            await File.WriteAllTextAsync(f, entry);
            MakeExecutable(f);
            files.Add(f);
            // GNOME: anders vraagt het bureaublad of het bestand vertrouwd is
            await RunQuietAsync("gio", "set", f, "metadata::trusted", "true");
        }
        return new(true, Done(files), files);
    }

    public static string DesktopEntry(string exe, string icon) => string.Join('\n',
        "[Desktop Entry]",
        "Type=Application",
        "Version=1.0",
        $"Name={AppName}",
        "GenericName=CAT control",
        "Comment=CAT control voor je transceiver (Hamlib rigctld)",
        $"Exec={ExecQuote(exe)}",
        $"Path={Path.GetDirectoryName(exe)}",
        $"Icon={icon}",
        "Terminal=false",
        "Categories=HamRadio;Utility;",
        "Keywords=CAT;Hamlib;rigctld;transceiver;radio;",
        $"StartupWMClass={AppName}",
        "");

    /// <summary>Exec= volgens de Desktop Entry spec: tussen aanhalingstekens, met escapes.</summary>
    public static string ExecQuote(string path)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in path)
        {
            // In aanhalingstekens moeten " ` $ \ geëscaped worden; daarna verdubbelt de
            // string-escape van het bestandsformaat elke backslash nog eens.
            if (c is '"' or '`' or '$') sb.Append("\\\\").Append(c);
            else if (c == '\\') sb.Append("\\\\\\\\");
            else if (c == '%') sb.Append("%%");
            else sb.Append(c);
        }
        return sb.Append('"').ToString();
    }

    private static async Task<string?> LinuxDesktopDirAsync()
    {
        var dir = (await RunQuietAsync("xdg-user-dir", "DESKTOP"))?.Trim();
        if (string.IsNullOrEmpty(dir) || dir == Home)
        {
            dir = new[] { "Desktop", "Bureaublad", "Schreibtisch" }.Select(d => Path.Combine(Home, d)).FirstOrDefault(Directory.Exists);
        }
        return dir;
    }

    private static void MakeExecutable(string file)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(file, File.GetUnixFileMode(file) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }

    /// <summary>Hulpprogramma draaien als het er is; ontbreekt het of faalt het, dan is dat geen probleem.</summary>
    private static async Task<string?> RunQuietAsync(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = await p.StandardOutput.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await p.WaitForExitAsync(cts.Token);
            return p.ExitCode == 0 ? output : null;
        }
        catch (Exception) { return null; }
    }

    private static string Done(IReadOnlyList<string> files) =>
        "Snelkoppeling gemaakt: " + string.Join(", ", files.Select(Where));

    private static string Where(string file)
    {
        if (file.Contains("applications", StringComparison.Ordinal)) return "programmamenu";
        if (file.Contains("Start Menu", StringComparison.OrdinalIgnoreCase) || file.Contains("Programs", StringComparison.Ordinal)) return "Startmenu";
        return "bureaublad";
    }
}
