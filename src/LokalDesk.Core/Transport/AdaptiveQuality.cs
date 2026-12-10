namespace LokalDesk.Core.Transport;

/// <summary>
/// Passt JPEG-Qualität und Bildgrösse an die Verbindung an. Gemessen wird pro Bild die Zeit
/// fürs Kodieren plus die Zeit bis zur Bestätigung aus dem Browser. Dauert das zu lange, sinkt
/// zuerst die Qualität und dann die Auflösung. Läuft es gut, geht beides wieder hoch.
/// </summary>
public sealed class AdaptiveQuality
{
    public const int MinQuality = 30;
    public const int MaxQuality = 85;
    public const int MaxEncodedWidth = 2560;

    private const double SlowMs = 85;
    private const double FastMs = 45;
    private const int FramesBeforeScaleDown = 6;
    private const int FramesBeforeScaleUp = 40;

    private static readonly double[] Levels = { 1.0, 0.75, 0.5 };

    private int _bestLevel;
    private int _level;
    private int _slowStreak;
    private int _fastStreak;
    private double _smoothed = -1;
    private int _sourceWidth;

    public int Quality { get; private set; } = 70;

    public double Scale => Levels[_level];

    /// <summary>Sehr grosse Bildschirme (z. B. 4K) werden von Anfang an verkleinert gesendet.</summary>
    public void SetSourceSize(int width)
    {
        if (width == _sourceWidth)
        {
            return;
        }

        _sourceWidth = width;
        _bestLevel = 0;
        while (_bestLevel < Levels.Length - 1 && width * Levels[_bestLevel] > MaxEncodedWidth)
        {
            _bestLevel++;
        }

        _level = Math.Max(_level, _bestLevel);
    }

    /// <summary>Meldet, wie lange das letzte Bild gebraucht hat.</summary>
    public void Report(double encodeMs, double roundTripMs)
    {
        var total = Math.Max(0, encodeMs) + Math.Max(0, roundTripMs);
        _smoothed = _smoothed < 0 ? total : (_smoothed * 0.7) + (total * 0.3);

        if (_smoothed > SlowMs)
        {
            _fastStreak = 0;
            if (Quality > MinQuality)
            {
                Quality = Math.Max(MinQuality, Quality - 6);
                _slowStreak = 0;
            }
            else if (++_slowStreak >= FramesBeforeScaleDown && _level < Levels.Length - 1)
            {
                _level++;
                _slowStreak = 0;
                Quality = 50;
                _smoothed = -1;
            }
        }
        else if (_smoothed < FastMs)
        {
            _slowStreak = 0;
            if (Quality < MaxQuality)
            {
                Quality = Math.Min(MaxQuality, Quality + 2);
                _fastStreak = 0;
            }
            else if (++_fastStreak >= FramesBeforeScaleUp && _level > _bestLevel)
            {
                _level--;
                _fastStreak = 0;
                Quality = 60;
                _smoothed = -1;
            }
        }
        else
        {
            _slowStreak = 0;
            _fastStreak = 0;
        }
    }
}
