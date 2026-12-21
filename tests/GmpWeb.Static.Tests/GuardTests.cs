// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Net;

namespace GmpWeb.Static.Tests;

/// <summary>The server's address checks: the datasheet download's public-address filter, the Host check of a
/// request that names no host, and a datasheet link shown instead of followed.</summary>
public class GuardTests
{
    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700::1111", true)]
    [InlineData("10.0.0.1", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("192.0.0.8", false)]        // IETF protocol assignments
    [InlineData("192.0.2.10", false)]       // documentation
    [InlineData("198.18.0.1", false)]       // benchmarking
    [InlineData("198.19.255.1", false)]
    [InlineData("198.51.100.7", false)]
    [InlineData("203.0.113.9", false)]
    [InlineData("240.0.0.1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("64:ff9b::a00:1", false)]   // NAT64 of 10.0.0.1
    [InlineData("2002:a00:1::1", false)]    // 6to4 of 10.0.0.1
    [InlineData("2002:808:808::1", true)]   // 6to4 of 8.8.8.8
    [InlineData("2001:0:4136:e378::1", false)]   // Teredo
    [InlineData("2001:db8::1", false)]      // documentation
    [InlineData("fd00::1", false)]
    public void PublicAddresses(string address, bool expected) => Assert.Equal(expected, Guard.Public(IPAddress.Parse(address)));

    [Fact]
    public void NoHostOnlyFromThisComputer()
    {
        var names = new HashSet<string>();
        Assert.True(Guard.HostAllowed(default, names, IPAddress.Loopback));
        Assert.True(Guard.HostAllowed(default, names, IPAddress.Parse("::ffff:127.0.0.1")));
        Assert.False(Guard.HostAllowed(default, names, IPAddress.Parse("192.168.1.5")));
        Assert.False(Guard.HostAllowed(default, names, null));
    }

    [Fact]
    public void DatasheetLinkIsShownEscaped()
    {
        var page = LoadApi.LinkPage("https://example.org/sheet?a=\"><script>x</script>");
        Assert.Contains("Open external link", page);
        Assert.Contains("example.org", page);
        Assert.DoesNotContain("<script>", page);
        Assert.DoesNotContain("href=", LoadApi.LinkPage("javascript:alert(1)//://"));
    }

    /// <summary>A symbolic link in the loads folder is followed to where it points (the check then sees outside).</summary>
    [Fact]
    public void LinksAreFollowed()
    {
        if (OperatingSystem.IsWindows()) return;   // links need rights there
        var top = Directory.CreateTempSubdirectory("gmpweb-links-").FullName;
        try
        {
            var hops = 0;
            var root = AppState.Real(Path.Combine(top, "loads"), ref hops)!;
            Directory.CreateDirectory(Path.Combine(top, "loads", "sub"));
            Directory.CreateDirectory(Path.Combine(top, "other"));
            Directory.CreateSymbolicLink(Path.Combine(top, "loads", "in"), Path.Combine(top, "loads", "sub"));
            Directory.CreateSymbolicLink(Path.Combine(top, "loads", "out"), Path.Combine(top, "other"));
            Directory.CreateSymbolicLink(Path.Combine(top, "loads", "loop"), Path.Combine(top, "loads", "loop"));
            Assert.Equal(Path.Combine(root, "sub", "a.grtload"), AppState.Real(Path.Combine(top, "loads", "in", "a.grtload"), ref hops));
            Assert.StartsWith(AppState.Real(Path.Combine(top, "other"), ref hops)!, AppState.Real(Path.Combine(top, "loads", "out", "a.grtload"), ref hops));
            hops = 0;
            Assert.Null(AppState.Real(Path.Combine(top, "loads", "loop", "a"), ref hops));
        }
        finally { Directory.Delete(top, true); }
    }
}
