using LokalDesk.Core.Transport;
using Xunit;

namespace LokalDesk.Tests;

public class QuickTunnelTests
{
    [Theory]
    [InlineData("2026-12-10T12:00:00Z INF |  https://stille-wolke-1234.trycloudflare.com                                     |", "stille-wolke-1234.trycloudflare.com")]
    [InlineData("https://a.trycloudflare.com", "a.trycloudflare.com")]
    [InlineData("Visit it at https://lila-kuh-99.trycloudflare.com/ now", "lila-kuh-99.trycloudflare.com")]
    public void FindetDieAdresseInDerAusgabeVonCloudflared(string line, string expected)
    {
        Assert.Equal(expected, QuickTunnel.FindHost(line));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("INF Thank you for trying Cloudflare Tunnel. ... (https://www.cloudflare.com/website-terms/)")]
    [InlineData("INF Requesting new quick Tunnel on trycloudflare.com...")]
    [InlineData("https://api.trycloudflare.com.boese.example/x")]
    [InlineData("http://unverschluesselt.trycloudflare.com")]
    [InlineData("https://-falsch.trycloudflare.com")]
    public void AndereZeilen_ErgebenKeineAdresse(string? line)
    {
        Assert.Null(QuickTunnel.FindHost(line));
    }

    [Theory]
    [InlineData("stille-wolke-1234.trycloudflare.com", true)]
    [InlineData("STILLE.trycloudflare.com", false)]
    [InlineData("a.b.trycloudflare.com", false)]
    [InlineData("trycloudflare.com", false)]
    [InlineData("x.trycloudflare.com/", false)]
    [InlineData("x.trycloudflare.com\n", false)]
    [InlineData(null, false)]
    public void PrueftDenHostnamen(string? host, bool valid)
    {
        Assert.Equal(valid, QuickTunnel.IsValidHost(host));
    }
}
