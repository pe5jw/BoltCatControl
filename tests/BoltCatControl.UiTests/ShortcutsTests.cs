namespace BoltCatControl.UiTests;

public class ShortcutsTests
{
    [Fact]
    public void Icoon_zit_in_de_app()
    {
        using var s = AppIcon.OpenPng();
        var head = new byte[8];
        Assert.Equal(8, s.Read(head, 0, 8));
        Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A }, head);
    }

    [Fact]
    public void Exec_regel_volgens_de_spec()
    {
        Assert.Equal("\"/home/joeri/BoltCatControl/BoltCatControl\"", Shortcuts.ExecQuote("/home/joeri/BoltCatControl/BoltCatControl"));
        Assert.Equal("\"/home/joeri/Mijn Apps/BoltCatControl\"", Shortcuts.ExecQuote("/home/joeri/Mijn Apps/BoltCatControl"));
        Assert.Equal("\"/opt/a\\\\$b/100%%\"", Shortcuts.ExecQuote("/opt/a$b/100%"));
    }

    [Fact]
    public void Desktop_entry()
    {
        var e = Shortcuts.DesktopEntry("/home/joeri/BoltCatControl/BoltCatControl", "/home/joeri/.local/share/icons/hicolor/256x256/apps/boltcatcontrol.png");
        Assert.StartsWith("[Desktop Entry]\n", e);
        Assert.Contains("\nType=Application\n", e);
        Assert.Contains("\nName=BoltCatControl\n", e);
        Assert.Contains("\nExec=\"/home/joeri/BoltCatControl/BoltCatControl\"\n", e);
        if (OperatingSystem.IsLinux()) Assert.Contains("\nPath=/home/joeri/BoltCatControl\n", e); // Windows maakt er \ van
        Assert.Contains("\nIcon=/home/joeri/.local/share/icons/hicolor/256x256/apps/boltcatcontrol.png\n", e);
        Assert.Contains("\nCategories=HamRadio;Utility;\n", e);
        Assert.Contains("\nTerminal=false\n", e);
    }

    [Fact]
    public async Task Linux_menu_en_bureaublad()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Path.Combine(Path.GetTempPath(), $"boltcat-sc-{Guid.NewGuid():N}");
        try
        {
            var data = Path.Combine(root, "share");
            var desk = Path.Combine(root, "Bureaublad");
            var r = await Shortcuts.CreateLinuxAsync("/opt/BoltCatControl/BoltCatControl", data, menu: true, desktopDir: desk);
            Assert.True(r.Success, r.Message);
            Assert.Equal(2, r.Files.Count);
            var menu = Path.Combine(data, "applications", "boltcatcontrol.desktop");
            Assert.True(File.Exists(menu));
            Assert.True(File.Exists(Path.Combine(desk, "boltcatcontrol.desktop")));
            Assert.True(File.Exists(Path.Combine(data, "icons", "hicolor", "256x256", "apps", "boltcatcontrol.png")));
            Assert.True(File.GetUnixFileMode(menu).HasFlag(UnixFileMode.UserExecute));
            Assert.Contains("programmamenu", r.Message);
            Assert.Contains("bureaublad", r.Message);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Windows_lnk()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), $"boltcat-sc-{Guid.NewGuid():N}");
        try
        {
            var exe = Path.Combine(root, "app's", "BoltCatControl.exe"); // aanhalingsteken in het pad
            Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
            File.WriteAllText(exe, "");
            var r = await Shortcuts.CreateWindowsAsync(exe, [Path.Combine(root, "Desktop"), Path.Combine(root, "Start Menu", "Programs")]);
            Assert.True(r.Success, r.Message);
            Assert.True(File.Exists(Path.Combine(root, "Desktop", "BoltCatControl.lnk")));
            Assert.True(File.Exists(Path.Combine(root, "Start Menu", "Programs", "BoltCatControl.lnk")));
            Assert.Contains("Startmenu", r.Message);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
