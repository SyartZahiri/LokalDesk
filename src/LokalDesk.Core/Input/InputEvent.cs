namespace LokalDesk.Core.Input;

public enum InputKind
{
    MouseMove,
    MouseDown,
    MouseUp,
    Wheel,
    KeyDown,
    KeyUp,
    ReleaseAll,
}

/// <summary>
/// Eine Eingabe aus dem Browser. Mauspositionen sind relativ (0 bis 1) zum Bildschirm,
/// Tasten werden über die physische Taste (KeyboardEvent.code) benannt.
/// </summary>
public readonly record struct InputEvent(
    InputKind Kind,
    double X = 0,
    double Y = 0,
    int Button = 0,
    int DeltaX = 0,
    int DeltaY = 0,
    string? Code = null);

/// <summary>Nimmt Eingaben entgegen und führt sie am PC aus.</summary>
public interface IInputSink
{
    void Handle(InputEvent input);

    /// <summary>Lässt alle noch gedrückten Tasten und Maustasten los.</summary>
    void ReleaseAll();
}
