using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace LokalDesk.Ui;

internal static class QrCodeImage
{
    /// <summary>
    /// Erzeugt den QR-Code als Bild mit einem Pixel pro Modul. Die Anzeige vergrössert es
    /// ohne Weichzeichnen, so bleibt es in jeder Grösse scharf.
    /// </summary>
    public static BitmapSource Create(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var modules = data.ModuleMatrix;
        var size = modules.Count;
        var pixels = new byte[size * size];
        for (var y = 0; y < size; y++)
        {
            var row = modules[y];
            for (var x = 0; x < size; x++)
            {
                pixels[(y * size) + x] = row[x] ? (byte)0 : (byte)255;
            }
        }

        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Gray8, null, pixels, size);
        bitmap.Freeze();
        return bitmap;
    }
}
