using LokalDesk.Core.Security;
using Xunit;

namespace LokalDesk.Tests;

public class SecretsTests
{
    [Fact]
    public void Token_HatMindestens128BitZufall()
    {
        var token = Secrets.NewToken();
        var base64 = token.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
        var bytes = Convert.FromBase64String(base64);

        Assert.True(bytes.Length * 8 >= 128, $"Nur {bytes.Length * 8} Bit");
        Assert.Equal(Secrets.TokenBytes, bytes.Length);
    }

    [Fact]
    public void Token_IstUrlSicher()
    {
        for (var i = 0; i < 200; i++)
        {
            Assert.Matches("^[A-Za-z0-9_-]+$", Secrets.NewToken());
        }
    }

    [Fact]
    public void Token_WiederholtSichNicht()
    {
        var tokens = Enumerable.Range(0, 2000).Select(_ => Secrets.NewToken()).ToHashSet();
        Assert.Equal(2000, tokens.Count);
    }

    [Fact]
    public void Pin_HatImmerSechsZiffern()
    {
        for (var i = 0; i < 5000; i++)
        {
            Assert.Matches("^[0-9]{6}$", Secrets.NewPin());
        }
    }

    [Fact]
    public void Pin_NutztDenGanzenBereichMitFuehrendenNullen()
    {
        // Bei 20'000 gleichverteilten PINs ist praktisch sicher, dass jede erste Ziffer vorkommt,
        // auch die 0. Fehlt eine, würde der Bereich nicht ausgeschöpft.
        var firstDigits = Enumerable.Range(0, 20_000).Select(_ => Secrets.NewPin()[0]).ToHashSet();
        Assert.Equal(10, firstDigits.Count);
    }

    [Theory]
    [InlineData("123456", "123456", true)]
    [InlineData("123456", "123457", false)]
    [InlineData("123456", "12345", false)]
    [InlineData("123456", "1234567", false)]
    [InlineData("123456", "", false)]
    [InlineData("123456", null, false)]
    [InlineData(null, null, false)]
    public void FixedTimeEquals_VergleichtRichtig(string? a, string? b, bool expected)
    {
        Assert.Equal(expected, Secrets.FixedTimeEquals(a, b));
    }
}
