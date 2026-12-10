using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using LokalDesk.Core.Transport;

namespace LokalDesk.Capture;

/// <summary>Kodiert ein aufgenommenes Bild mit GDI+ als JPEG, bei Bedarf verkleinert.</summary>
internal sealed class JpegEncoder : IFrameEncoder
{
    private static readonly ImageCodecInfo Codec =
        ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    private readonly MemoryStream _stream = new(512 * 1024);
    private readonly Dictionary<int, EncoderParameters> _parameters = new();
    private Bitmap? _scaled;

    /// <summary>Das Ergebnis ist bis zum nächsten Aufruf gültig.</summary>
    public ReadOnlyMemory<byte> Encode(ScreenFrame frame, int quality, double scale)
    {
        _stream.SetLength(0);
        var parameters = ParametersFor(quality);

        // Legt nur eine Hülle um den vorhandenen Speicher, es wird nichts kopiert.
        using var source = new Bitmap(frame.Width, frame.Height, frame.Stride, PixelFormat.Format32bppRgb, frame.Data);
        if (scale >= 0.999)
        {
            source.Save(_stream, Codec, parameters);
        }
        else
        {
            var width = Math.Max(2, (int)(frame.Width * scale) & ~1);
            var height = Math.Max(2, (int)(frame.Height * scale) & ~1);
            if (_scaled is null || _scaled.Width != width || _scaled.Height != height)
            {
                _scaled?.Dispose();
                _scaled = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            }

            using (var graphics = Graphics.FromImage(_scaled))
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.InterpolationMode = InterpolationMode.Bilinear;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                graphics.DrawImage(source, new Rectangle(0, 0, width, height),
                    0, 0, frame.Width, frame.Height, GraphicsUnit.Pixel);
            }

            _scaled.Save(_stream, Codec, parameters);
        }

        return _stream.GetBuffer().AsMemory(0, (int)_stream.Length);
    }

    public void Dispose()
    {
        _scaled?.Dispose();
        foreach (var parameters in _parameters.Values)
        {
            parameters.Dispose();
        }

        _parameters.Clear();
        _stream.Dispose();
    }

    private EncoderParameters ParametersFor(int quality)
    {
        quality = Math.Clamp(quality, 1, 100);
        if (!_parameters.TryGetValue(quality, out var parameters))
        {
            parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality);
            _parameters[quality] = parameters;
        }

        return parameters;
    }
}
