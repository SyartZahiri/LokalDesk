using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using LokalDesk.Capture;
using LokalDesk.Core.Input;
using LokalDesk.Core.Transport;
using LokalDesk.Input;
using LokalDesk.Native;
using Xunit;

namespace LokalDesk.WindowsTests;

public class JpegEncoderTests
{
    private static IntPtr Gradient(int width, int height)
    {
        var buffer = Marshal.AllocHGlobal(width * height * 4);
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = ((y * width) + x) * 4;
                pixels[i] = (byte)(x * 255 / width);     // Blau
                pixels[i + 1] = (byte)(y * 255 / height); // Grün
                pixels[i + 2] = 200;                      // Rot
            }
        }

        Marshal.Copy(pixels, 0, buffer, pixels.Length);
        return buffer;
    }

    [Theory]
    [InlineData(1.0, 320, 200)]
    [InlineData(0.5, 160, 100)]
    [InlineData(0.75, 240, 150)]
    public void Kodiert_GueltigesJpeg_InDerErwartetenGroesse(double scale, int expectedWidth, int expectedHeight)
    {
        var buffer = Gradient(320, 200);
        try
        {
            using var encoder = new JpegEncoder();
            var jpeg = encoder.Encode(new ScreenFrame(buffer, 320, 200, 320 * 4), 70, scale).ToArray();

            Assert.Equal(0xFF, jpeg[0]);
            Assert.Equal(0xD8, jpeg[1]);
            using var image = new Bitmap(new MemoryStream(jpeg));
            Assert.Equal(expectedWidth, image.Width);
            Assert.Equal(expectedHeight, image.Height);

            // Farben stimmen ungefähr: rechts unten ist viel Blau und Grün, Rot überall 200.
            var pixel = image.GetPixel(image.Width - 2, image.Height - 2);
            Assert.InRange(pixel.R, 170, 230);
            Assert.True(pixel.B > 200, $"Blau {pixel.B}");
            Assert.True(pixel.G > 200, $"Grün {pixel.G}");
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [Fact]
    public void HoehereQualitaet_ErgibtGroessereDatei()
    {
        var buffer = Gradient(320, 200);
        try
        {
            using var encoder = new JpegEncoder();
            var frame = new ScreenFrame(buffer, 320, 200, 320 * 4);
            var low = encoder.Encode(frame, 30, 1.0).Length;
            var high = encoder.Encode(frame, 85, 1.0).Length;
            Assert.True(high > low, $"{high} <= {low}");
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}

public class GdiScreenSourceTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public GdiScreenSourceTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    // Der Testprozess ist anders als die App nicht DPI-aware und sähe sonst einen verkleinerten
    // Bildschirm. Für die Zeitmessung zählt die echte Auflösung.
    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [Fact]
    public void AufnahmeUndKodierung_ZeitProBildWirdGemessen()
    {
        SetThreadDpiAwarenessContext(new IntPtr(-4)); // Per-Monitor V2, wie im Manifest der App
        using var source = new GdiScreenSource();
        using var encoder = new JpegEncoder();
        Assert.True(source.TryCapture(force: true, out var first));
        var quality = new AdaptiveQuality();
        quality.SetSourceSize(first.Width);
        encoder.Encode(first, quality.Quality, quality.Scale); // Aufwärmen

        const int rounds = 30;
        long captureTicks = 0, encodeTicks = 0, bytes = 0;
        for (var i = 0; i < rounds; i++)
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            Assert.True(source.TryCapture(force: true, out var frame));
            var middle = System.Diagnostics.Stopwatch.GetTimestamp();
            bytes += encoder.Encode(frame, quality.Quality, quality.Scale).Length;
            encodeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - middle;
            captureTicks += middle - start;
        }

        var captureMs = captureTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / rounds;
        var encodeMs = encodeTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / rounds;
        _output.WriteLine($"{first.Width}x{first.Height}, Stufe {quality.Scale}, Qualität {quality.Quality}: " +
                          $"Aufnahme {captureMs:0.0} ms, JPEG {encodeMs:0.0} ms, {bytes / rounds / 1024} KB pro Bild, " +
                          $"höchstens {1000 / (captureMs + encodeMs):0} Bilder/s");

        // Die Zeit hängt von Auflösung und Grafikkarte ab und wird nur ausgegeben (Testausgabe mit
        // --logger "console;verbosity=detailed"). Geprüft wird bloss, dass nichts völlig aus dem Ruder läuft.
        Assert.True(captureMs + encodeMs < 500, $"Aufnahme und Kodierung brauchen {captureMs + encodeMs:0.0} ms pro Bild");
    }

    [Fact]
    public void NimmtDenHauptmonitorInEchtenPixelnAuf()
    {
        using var source = new GdiScreenSource();

        Assert.True(source.TryCapture(force: true, out var frame));

        Assert.Equal(NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN), frame.Width);
        Assert.Equal(NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN), frame.Height);
        Assert.Equal(frame.Width * 4, frame.Stride);
        Assert.NotEqual(IntPtr.Zero, frame.Data);
    }

    [Fact]
    public void AufnahmeLaesstSichAlsJpegKodieren()
    {
        using var source = new GdiScreenSource();
        using var encoder = new JpegEncoder();

        Assert.True(source.TryCapture(force: true, out var frame));
        var jpeg = encoder.Encode(frame, 60, 1.0).ToArray();

        using var image = new Bitmap(new MemoryStream(jpeg));
        Assert.Equal(frame.Width, image.Width);
        Assert.Equal(frame.Height, image.Height);
    }

    [Fact]
    public void WiederholteAufnahmen_VerlierenKeineGdiObjekte()
    {
        using var source = new GdiScreenSource();
        for (var i = 0; i < 300; i++)
        {
            source.TryCapture(force: true, out _);
        }

        Assert.True(source.TryCapture(force: true, out _));
    }
}

public class InputInjectorTests
{
    [Fact]
    public void OhneFreigabe_WirdNichtsAusgefuehrt()
    {
        // Ausgeschaltet darf der Injektor den Mauszeiger nicht bewegen.
        Assert.True(GetCursorPos(out var before));
        var injector = new InputInjector();

        injector.Handle(new InputEvent(InputKind.MouseMove, 0.5, 0.5));
        injector.Handle(new InputEvent(InputKind.MouseMove, 0.1, 0.9));
        Thread.Sleep(100);

        Assert.True(GetCursorPos(out var after));
        Assert.False(injector.Enabled);
        Assert.Equal(before.X, after.X);
        Assert.Equal(before.Y, after.Y);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativeMethods.POINT point);
}
