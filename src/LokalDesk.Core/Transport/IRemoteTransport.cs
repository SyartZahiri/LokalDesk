using LokalDesk.Core.Input;

namespace LokalDesk.Core.Transport;

/// <summary>
/// Ein aufgenommenes Bild des Hauptmonitors: 32 Bit pro Pixel (BGRX), Zeilen von oben nach unten.
/// Der Speicher gehört der Bildquelle und ist nur bis zur nächsten Aufnahme gültig.
/// </summary>
public readonly record struct ScreenFrame(IntPtr Data, int Width, int Height, int Stride);

/// <summary>Liefert Bilder des Bildschirms.</summary>
public interface IScreenSource : IDisposable
{
    /// <summary>
    /// Nimmt ein Bild auf. Gibt false zurück, wenn sich seit dem letzten gelieferten Bild nichts
    /// geändert hat (ausser bei <paramref name="force"/>) oder die Aufnahme gerade nicht möglich ist.
    /// </summary>
    bool TryCapture(bool force, out ScreenFrame frame);
}

/// <summary>
/// Kodiert ein Bild für den Versand. Die Windows-App bringt dafür einen JPEG-Kodierer mit.
/// </summary>
public interface IFrameEncoder : IDisposable
{
    /// <summary>
    /// Kodiert das Bild in der gewünschten Qualität (1 bis 100) und Verkleinerung (1.0 = Originalgrösse).
    /// Das Ergebnis ist bis zum nächsten Aufruf gültig.
    /// </summary>
    ReadOnlyMemory<byte> Encode(ScreenFrame frame, int quality, double scale);
}

/// <summary>
/// Die Verbindung zur zugreifenden Person: Bilder hin, Eingaben zurück.
///
/// Heute gibt es eine Umsetzung (JPEG-Einzelbilder über WebSocket). Die Schnittstelle bekommt
/// absichtlich rohe Bilder und kümmert sich selbst um Kodierung und Flusskontrolle. So kann
/// später eine WebRTC-Umsetzung mit H.264 an ihre Stelle treten, ohne dass Aufnahme,
/// Eingabe oder Sitzungsverwaltung geändert werden müssen.
/// </summary>
public interface IRemoteTransport
{
    /// <summary>Eine Eingabe der Gegenseite ist angekommen.</summary>
    event Action<InputEvent>? InputReceived;

    /// <summary>
    /// Wartet, bis die Gegenseite ein weiteres Bild aufnehmen kann. Solange das nicht der Fall
    /// ist, soll gar nicht erst aufgenommen werden: Bilder werden übersprungen, nicht gestaut.
    /// </summary>
    Task WaitUntilReadyForFrameAsync(CancellationToken cancellationToken);

    /// <summary>Kodiert und sendet ein Bild. Der Bildspeicher wird nur während des Aufrufs gelesen.</summary>
    Task SendFrameAsync(ScreenFrame frame, CancellationToken cancellationToken);

    /// <summary>Verarbeitet eingehende Nachrichten. Kehrt zurück, wenn die Gegenseite weg ist.</summary>
    Task RunAsync(CancellationToken cancellationToken);
}
