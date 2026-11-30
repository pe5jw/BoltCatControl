using BoltCat.Core;

namespace BoltCat.Core.Tests;

public class NetAddressTests
{
    [Theory]
    [InlineData("192.168.2.102:5001", "192.168.2.102", 5001)]
    [InlineData(" radio.local:4001 ", "radio.local", 4001)]
    [InlineData("boltthin1:5001", "boltthin1", 5001)]
    [InlineData("[::1]:5001", "::1", 5001)]
    [InlineData("[fe80::1%eth0]:65535", "fe80::1%eth0", 65535)]
    public void Herkent_host_en_poort(string text, string host, int port)
    {
        Assert.True(NetAddress.TryParse(text, out var h, out var p));
        Assert.Equal(host, h);
        Assert.Equal(port, p);
    }

    [Theory]
    [InlineData("COM7")]
    [InlineData("/dev/ttyUSB0")]
    [InlineData(@"C:\dev\poort")]
    [InlineData("host:0")]
    [InlineData("host:70000")]
    [InlineData("host:")]
    [InlineData(":5001")]
    [InlineData("::1:5001")]
    [InlineData("")]
    [InlineData(null)]
    public void Geen_netwerkadres(string? text)
    {
        Assert.False(NetAddress.TryParse(text, out _, out _));
    }

    [Fact]
    public void Format_voor_rigctld()
    {
        Assert.Equal("192.168.2.102:5001", NetAddress.Format("192.168.2.102", 5001));
        Assert.Equal("[::1]:5001", NetAddress.Format("::1", 5001));
        Assert.True(NetAddress.TryParse(NetAddress.Format("::1", 5001), out var h, out var p));
        Assert.Equal(("::1", 5001), (h, p));
    }

    [Fact]
    public void Rigctld_krijgt_het_adres_als_r()
    {
        var args = new RigctldOptions { Model = 1043, SerialPort = "192.168.2.102:5001" }.BuildArguments().ToList();
        var i = args.IndexOf("-r");
        Assert.True(i >= 0);
        Assert.Equal("192.168.2.102:5001", args[i + 1]);
        Assert.DoesNotContain("-s", args);
    }
}
