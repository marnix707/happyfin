using System.Net;
using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using Xunit;

namespace Jellyfin.Plugin.HappyFin.Tests;

public class LocalNetworkClassifierTests
{
    private static bool IsLocal(string ip, string? extra = null) =>
        new LocalNetworkClassifier(extra).IsLocal(IPAddress.Parse(ip));

    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("172.16.0.0")]
    [InlineData("172.17.0.5")]      // Docker-bridge
    [InlineData("172.31.255.255")]
    [InlineData("192.168.0.1")]
    [InlineData("192.168.255.255")]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.10.10")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd12:3456:789a::1")]   // IPv6 ULA
    [InlineData("::ffff:192.168.1.5")]  // IPv4-mapped
    public void Local_addresses_are_local(string ip) => Assert.True(IsLocal(ip));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("172.15.255.255")]  // net vóór 172.16/12
    [InlineData("172.32.0.0")]      // net na 172.16/12
    [InlineData("192.167.255.255")]
    [InlineData("192.169.0.0")]
    [InlineData("11.0.0.1")]
    [InlineData("100.64.0.1")]      // CGNAT/Tailscale is NIET RFC1918 (alleen lokaal via extra lijst)
    [InlineData("2606:4700:4700::1111")]
    [InlineData("::ffff:8.8.8.8")]
    public void Public_addresses_are_external(string ip) => Assert.False(IsLocal(ip));

    [Fact]
    public void Extra_cidr_is_honoured_with_exact_boundaries()
    {
        const string extra = "100.64.0.0/10";   // 100.64.0.0 - 100.127.255.255
        Assert.True(IsLocal("100.64.0.0", extra));
        Assert.True(IsLocal("100.127.255.255", extra));
        Assert.False(IsLocal("100.63.255.255", extra));
        Assert.False(IsLocal("100.128.0.0", extra));
    }

    [Fact]
    public void Extra_entries_accept_single_ips_and_various_separators()
    {
        var c = new LocalNetworkClassifier("203.0.113.7, 198.51.100.0/24;\n2001:db8::/32");
        Assert.Empty(c.InvalidEntries);
        Assert.True(c.IsLocal(IPAddress.Parse("203.0.113.7")));
        Assert.False(c.IsLocal(IPAddress.Parse("203.0.113.8")));
        Assert.True(c.IsLocal(IPAddress.Parse("198.51.100.200")));
        Assert.True(c.IsLocal(IPAddress.Parse("2001:db8:1::1")));
        Assert.False(c.IsLocal(IPAddress.Parse("2001:db9::1")));
    }

    [Fact]
    public void Extra_cidr_with_host_bits_set_still_matches_the_network()
    {
        Assert.True(IsLocal("192.0.2.200", "192.0.2.5/24"));
        Assert.False(IsLocal("192.0.3.1", "192.0.2.5/24"));
    }

    [Theory]
    [InlineData("banana")]
    [InlineData("10.1")]               // steno
    [InlineData("1.2.3.4/33")]
    [InlineData("1.2.3.4/-1")]
    [InlineData("1.2.3.4/abc")]
    [InlineData("0.0.0.0/0")]          // zou alles lokaal maken
    [InlineData("128.0.0.0/1")]        // idem, de helft van het internet
    [InlineData("0.0.0.0/7")]          // onder de ondergrens van /8
    [InlineData("::/0")]
    public void Invalid_or_too_broad_extra_entries_are_rejected_and_never_make_the_internet_local(string entry)
    {
        var c = new LocalNetworkClassifier(entry);
        Assert.Equal([entry], c.InvalidEntries);
        Assert.False(c.IsLocal(IPAddress.Parse("8.8.8.8")));
        Assert.False(c.IsLocal(IPAddress.Parse("1.2.3.4")));
        Assert.False(c.IsLocal(IPAddress.Parse("2606:4700:4700::1111")));
    }

    [Fact]
    public void Null_or_empty_extra_is_fine()
    {
        Assert.Empty(new LocalNetworkClassifier(null).InvalidEntries);
        Assert.Empty(new LocalNetworkClassifier("  ,; ").InvalidEntries);
    }

    [Theory]
    [InlineData("1.2.3.4", "1.2.3.4")]
    [InlineData(" 1.2.3.4 ", "1.2.3.4")]
    [InlineData("1.2.3.4:8096", "1.2.3.4")]
    [InlineData("::1", "::1")]
    [InlineData("[::1]:8096", "::1")]
    [InlineData("2001:db8::5", "2001:db8::5")]
    public void TryParseAddress_understands_what_jellyfin_may_report(string raw, string expected)
    {
        Assert.True(LocalNetworkClassifier.TryParseAddress(raw, out var ip));
        Assert.Equal(IPAddress.Parse(expected), ip);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1")]            // IPAddress.TryParse zou hier 0.0.0.1 van maken
    [InlineData("3232235777")]   // idem: decimaal getal
    [InlineData("garbage")]
    public void TryParseAddress_rejects_unknowns(string? raw) =>
        Assert.False(LocalNetworkClassifier.TryParseAddress(raw, out _));

    [Theory]
    [InlineData("172.18.0.1", true)]    // Docker gateway: the proxy/tunnel (Newt) arrives from here
    [InlineData("127.0.0.1", true)]
    [InlineData("10.20.30.40", false)]  // still local: not in the proxy list
    [InlineData("192.168.1.5", false)]
    public void Proxy_ranges_count_as_external_and_win_over_local(string ip, bool external)
    {
        var c = new LocalNetworkClassifier(null, "172.16.0.0/12, 127.0.0.0/8");
        Assert.Equal(!external, c.IsLocal(IPAddress.Parse(ip)));
    }

    [Fact]
    public void Proxy_range_wins_over_extra_local_range()
    {
        var c = new LocalNetworkClassifier("203.0.113.0/24", "203.0.113.7");
        Assert.True(c.IsLocal(IPAddress.Parse("203.0.113.8")));
        Assert.False(c.IsLocal(IPAddress.Parse("203.0.113.7")));
    }

    [Theory]
    [InlineData("0.0.0.0/0")]   // would make everything external, including the LAN
    [InlineData("10.0.0.0/7")]
    [InlineData("nonsense")]
    public void Too_broad_or_invalid_proxy_ranges_are_rejected_and_ignored(string entry)
    {
        var c = new LocalNetworkClassifier(null, entry);
        Assert.Single(c.InvalidEntries);
        Assert.True(c.IsLocal(IPAddress.Parse("192.168.1.5")));
        Assert.True(c.IsLocal(IPAddress.Parse("10.1.1.1")));
    }

    [Fact]
    public void Default_configuration_treats_proxy_addresses_as_external()
    {
        var cfg = new Jellyfin.Plugin.HappyFin.Configuration.PluginConfiguration();
        var c = new LocalNetworkClassifier(cfg.StreamLimitExtraLocalNetworks, cfg.StreamLimitProxyNetworks);
        Assert.Empty(c.InvalidEntries);
        Assert.False(c.IsLocal(IPAddress.Parse("172.17.0.1")));
        Assert.False(c.IsLocal(IPAddress.Parse("100.89.0.2")));
        Assert.True(c.IsLocal(IPAddress.Parse("192.168.1.20")));
    }
}
