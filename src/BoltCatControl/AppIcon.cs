using Avalonia.Controls;

namespace BoltCatControl;

/// <summary>
/// Het app-icoon (Assets/icon.png, ingebakken in de exe). Windows krijgt daarnaast
/// Assets/icon.ico als exe-icoon (ApplicationIcon), voor de Verkenner en snelkoppelingen.
/// </summary>
public static class AppIcon
{
    private const string Resource = "BoltCatControl.icon.png";

    public static Stream OpenPng() =>
        typeof(AppIcon).Assembly.GetManifestResourceStream(Resource)
        ?? throw new InvalidOperationException($"Resource {Resource} ontbreekt");

    /// <summary>Icoon voor de titelbalk en de taakbalk.</summary>
    public static WindowIcon? Window()
    {
        try
        {
            using var s = OpenPng();
            return new WindowIcon(s);
        }
        catch (Exception) { return null; } // zonder icoon is ook goed
    }

    /// <summary>PNG naar schijf (Linux .desktop-bestanden hebben een echt bestand nodig).</summary>
    public static void WritePng(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var src = OpenPng();
        using var dst = File.Create(path);
        src.CopyTo(dst);
    }
}
