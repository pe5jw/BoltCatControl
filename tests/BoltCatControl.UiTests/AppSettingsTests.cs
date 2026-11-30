
namespace BoltCatControl.UiTests;

public class AppSettingsTests
{
    private static string Temp() => Path.Combine(Path.GetTempPath(), $"boltcat-settings-{Guid.NewGuid():N}.json");

    [Fact]
    public void Tcp_gaat_als_r_naar_rigctld_zonder_baud()
    {
        var s = new AppSettings { RigModel = 1043, Link = RigLink.Tcp, NetHost = "192.168.2.102", NetPort = 5001, Baud = 9600, SerialPort = "COM7" };
        Assert.True(s.IsConfigured);
        Assert.Equal("192.168.2.102:5001", s.RigPath);
        var c = s.ToConnection();
        Assert.Equal("192.168.2.102:5001", c.SerialPort);
        Assert.Null(c.Baud);
    }

    [Fact]
    public void Com_poort_blijft_zoals_het_was()
    {
        var s = new AppSettings { RigModel = 1043, SerialPort = "COM7", Baud = 9600, NetHost = "192.168.2.102", NetPort = 5001 };
        var c = s.ToConnection();
        Assert.Equal("COM7", c.SerialPort);
        Assert.Equal(9600, c.Baud);
    }

    [Fact]
    public void Tcp_zonder_adres_is_niet_ingesteld()
    {
        Assert.False(new AppSettings { RigModel = 1043, Link = RigLink.Tcp, NetHost = "", NetPort = 5001 }.IsConfigured);
        Assert.False(new AppSettings { RigModel = 1043, Link = RigLink.Tcp, NetHost = "radio", NetPort = 0 }.IsConfigured);
    }

    [Fact]
    public void Oud_host_poort_in_SerialPort_wordt_tcp()
    {
        var path = Temp();
        try
        {
            File.WriteAllText(path, """{ "RigModel": 1043, "SerialPort": "192.168.2.102:5001", "Baud": 9600 }""");
            var s = AppSettings.Load(path);
            Assert.Equal(RigLink.Tcp, s.Link);
            Assert.Equal("192.168.2.102", s.NetHost);
            Assert.Equal(5001, s.NetPort);
            Assert.Equal("", s.SerialPort);
            Assert.Equal("192.168.2.102:5001", s.RigPath);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Opslaan_en_laden_houdt_tcp_vast()
    {
        var path = Temp();
        try
        {
            new AppSettings { RigModel = 1043, Link = RigLink.Tcp, NetHost = "boltthin1", NetPort = 5001, SerialPort = "COM7" }.Save(path);
            Assert.Contains("\"Tcp\"", File.ReadAllText(path));
            var s = AppSettings.Load(path);
            Assert.Equal(RigLink.Tcp, s.Link);
            Assert.Equal("boltthin1:5001", s.RigPath);
            Assert.Equal("COM7", s.SerialPort); // COM-keuze blijft bewaard voor als je terugschakelt
        }
        finally { File.Delete(path); }
    }
}
