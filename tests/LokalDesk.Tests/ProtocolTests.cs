using System.Text;
using LokalDesk.Core.Input;
using LokalDesk.Core.Protocol;
using LokalDesk.Core.Transport;
using Xunit;

namespace LokalDesk.Tests;

public class ClientMessageTests
{
    private static bool Parse(string json, out ClientMessage message) =>
        ClientMessage.TryParse(Encoding.UTF8.GetBytes(json), out message);

    [Fact]
    public void Hello_LiefertNameUndPin()
    {
        Assert.True(Parse("""{"t":"hello","name":"Max","pin":"123456"}""", out var message));
        Assert.Equal(ClientMessageType.Hello, message.Type);
        Assert.Equal("Max", message.Name);
        Assert.Equal("123456", message.Pin);
    }

    [Theory]
    [InlineData("""{"t":"ack"}""", ClientMessageType.Ack)]
    [InlineData("""{"t":"pong"}""", ClientMessageType.Pong)]
    [InlineData("""{"t":"bye"}""", ClientMessageType.Bye)]
    public void EinfacheNachrichten(string json, ClientMessageType expected)
    {
        Assert.True(Parse(json, out var message));
        Assert.Equal(expected, message.Type);
    }

    [Fact]
    public void Mausbewegung_IstRelativ()
    {
        Assert.True(Parse("""{"t":"mm","x":0.25,"y":0.75}""", out var message));
        Assert.Equal(ClientMessageType.Input, message.Type);
        Assert.Equal(new InputEvent(InputKind.MouseMove, 0.25, 0.75), message.Input);
    }

    [Theory]
    [InlineData("""{"t":"mm","x":-3,"y":7}""", 0, 1)]
    [InlineData("""{"t":"mm","x":1e300,"y":-1e300}""", 1, 0)]
    public void Koordinaten_WerdenAufNullBisEinsBegrenzt(string json, double x, double y)
    {
        Assert.True(Parse(json, out var message));
        Assert.Equal(x, message.Input.X);
        Assert.Equal(y, message.Input.Y);
    }

    [Fact]
    public void Klick_MitTaste()
    {
        Assert.True(Parse("""{"t":"md","b":2,"x":0.5,"y":0.5}""", out var down));
        Assert.Equal(new InputEvent(InputKind.MouseDown, 0.5, 0.5, 2), down.Input);
        Assert.True(Parse("""{"t":"mu","b":2,"x":0.5,"y":0.5}""", out var up));
        Assert.Equal(InputKind.MouseUp, up.Input.Kind);
    }

    [Fact]
    public void Mausrad_WirdBegrenzt()
    {
        Assert.True(Parse("""{"t":"mw","x":0.1,"y":0.2,"dx":0,"dy":-100}""", out var message));
        Assert.Equal(InputKind.Wheel, message.Input.Kind);
        Assert.Equal(-100, message.Input.DeltaY);

        Assert.True(Parse("""{"t":"mw","x":0.1,"y":0.2,"dx":0,"dy":99999999}""", out var huge));
        Assert.Equal(12_000, huge.Input.DeltaY);
    }

    [Fact]
    public void Taste_UeberCode()
    {
        Assert.True(Parse("""{"t":"kd","c":"KeyA"}""", out var down));
        Assert.Equal(new InputEvent(InputKind.KeyDown, Code: "KeyA"), down.Input);
        Assert.True(Parse("""{"t":"ku","c":"KeyA"}""", out var up));
        Assert.Equal(InputKind.KeyUp, up.Input.Kind);
    }

    [Fact]
    public void AllesLoslassen()
    {
        Assert.True(Parse("""{"t":"ra"}""", out var message));
        Assert.Equal(InputKind.ReleaseAll, message.Input.Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("kein json")]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("{}")]
    [InlineData("""{"t":5}""")]
    [InlineData("""{"t":"unbekannt"}""")]
    [InlineData("""{"t":"mm"}""")]
    [InlineData("""{"t":"mm","x":"0.5","y":0.5}""")]
    [InlineData("""{"t":"md","b":9,"x":0.5,"y":0.5}""")]
    [InlineData("""{"t":"md","b":-1,"x":0.5,"y":0.5}""")]
    [InlineData("""{"t":"kd"}""")]
    [InlineData("""{"t":"kd","c":""}""")]
    [InlineData("""{"t":"kd","c":5}""")]
    [InlineData("""{"t":"kd","c":"EinVielZuLangerTastenNameDerNichtStimmenKann"}""")]
    [InlineData("""{"t":"mm","x":0.5,"y":0.5""")]
    [InlineData("""{"t":"hello","name":{"a":{"b":{"c":{"d":1}}}}}""")]
    public void Unsinn_WirdVerworfen(string json)
    {
        Assert.False(Parse(json, out _));
    }

    [Fact]
    public void ZuGrosseNachricht_WirdVerworfen()
    {
        var json = """{"t":"hello","name":"Max","pin":"123456","x":" """ + new string('a', 3000) + "\"}";
        Assert.False(Parse(json, out _));
    }

    [Fact]
    public void ZuLangerName_KommtAlsNullAn()
    {
        var json = """{"t":"hello","name":" """ + new string('a', 300) + "\",\"pin\":\"123456\"}";
        Assert.True(Parse(json, out var message));
        Assert.Null(message.Name);
    }
}

public class KeyMapTests
{
    [Theory]
    [InlineData("KeyA", 0x1E, false)]
    [InlineData("KeyZ", 0x2C, false)]
    [InlineData("KeyY", 0x15, false)]
    [InlineData("Digit1", 0x02, false)]
    [InlineData("Enter", 0x1C, false)]
    [InlineData("NumpadEnter", 0x1C, true)]
    [InlineData("ControlLeft", 0x1D, false)]
    [InlineData("ControlRight", 0x1D, true)]
    [InlineData("AltLeft", 0x38, false)]
    [InlineData("AltRight", 0x38, true)]
    [InlineData("ArrowUp", 0x48, true)]
    [InlineData("Numpad8", 0x48, false)]
    [InlineData("Delete", 0x53, true)]
    [InlineData("MetaLeft", 0x5B, true)]
    [InlineData("IntlBackslash", 0x56, false)]
    [InlineData("F24", 0x76, false)]
    public void Code_WirdZumScancode(string code, int scanCode, bool extended)
    {
        Assert.True(KeyMap.TryGet(code, out var key));
        Assert.Equal((ushort)scanCode, key.ScanCode);
        Assert.Equal(extended, key.Extended);
        Assert.Equal(0, key.VirtualKey);
    }

    [Theory]
    [InlineData("Pause", 0x13)]
    [InlineData("NumLock", 0x90)]
    public void MehrdeutigeTasten_LaufenUeberDenVirtuellenCode(string code, int virtualKey)
    {
        Assert.True(KeyMap.TryGet(code, out var key));
        Assert.Equal((ushort)virtualKey, key.VirtualKey);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("keya")]
    [InlineData("Unidentified")]
    [InlineData("Power")]
    public void UnbekannteCodes_WerdenAbgelehnt(string? code)
    {
        Assert.False(KeyMap.TryGet(code, out _));
    }

    [Fact]
    public void KeineTasteIstDoppeltBelegt()
    {
        var defs = KeyMap.Codes.Select(code =>
        {
            Assert.True(KeyMap.TryGet(code, out var key));
            return key;
        }).ToList();

        Assert.Equal(KeyMap.Count, defs.Distinct().Count());
        Assert.All(defs, key => Assert.True(key.ScanCode != 0 || key.VirtualKey != 0));
    }

    [Fact]
    public void AlleBuchstabenZiffernUndFunktionstastenSindDa()
    {
        foreach (var letter in "ABCDEFGHIJKLMNOPQRSTUVWXYZ")
        {
            Assert.True(KeyMap.TryGet("Key" + letter, out _), "Key" + letter);
        }

        for (var digit = 0; digit <= 9; digit++)
        {
            Assert.True(KeyMap.TryGet("Digit" + digit, out _));
            Assert.True(KeyMap.TryGet("Numpad" + digit, out _));
        }

        for (var f = 1; f <= 24; f++)
        {
            Assert.True(KeyMap.TryGet("F" + f, out _));
        }
    }
}

public class AdaptiveQualityTests
{
    [Fact]
    public void LangsameVerbindung_SenktErstQualitaet_DannAufloesung()
    {
        var quality = new AdaptiveQuality();
        quality.SetSourceSize(1920);
        var start = quality.Quality;

        quality.Report(30, 200);
        Assert.True(quality.Quality < start);
        Assert.Equal(1.0, quality.Scale);

        for (var i = 0; i < 60; i++)
        {
            quality.Report(30, 200);
        }

        Assert.True(quality.Scale < 1.0);
        Assert.InRange(quality.Quality, AdaptiveQuality.MinQuality, AdaptiveQuality.MaxQuality);
    }

    [Fact]
    public void SchnelleVerbindung_HebtQualitaetBisZurObergrenze()
    {
        var quality = new AdaptiveQuality();
        quality.SetSourceSize(1920);
        for (var i = 0; i < 100; i++)
        {
            quality.Report(8, 10);
        }

        Assert.Equal(AdaptiveQuality.MaxQuality, quality.Quality);
        Assert.Equal(1.0, quality.Scale);
    }

    [Fact]
    public void NachEinemEinbruch_ErholtSichDieAufloesungWieder()
    {
        var quality = new AdaptiveQuality();
        quality.SetSourceSize(1920);
        for (var i = 0; i < 80; i++)
        {
            quality.Report(30, 300);
        }

        Assert.True(quality.Scale < 1.0);

        for (var i = 0; i < 400; i++)
        {
            quality.Report(5, 10);
        }

        Assert.Equal(1.0, quality.Scale);
    }

    [Theory]
    [InlineData(1920, 1.0)]
    [InlineData(2560, 1.0)]
    [InlineData(3840, 0.5)]
    public void GrosseBildschirme_WerdenVerkleinertGesendet(int width, double expectedScale)
    {
        var quality = new AdaptiveQuality();
        quality.SetSourceSize(width);
        Assert.Equal(expectedScale, quality.Scale);

        // Auch bei bester Verbindung geht es nicht über die Obergrenze hinaus.
        for (var i = 0; i < 400; i++)
        {
            quality.Report(5, 10);
        }

        Assert.Equal(expectedScale, quality.Scale);
    }
}
