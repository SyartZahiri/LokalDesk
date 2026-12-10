namespace LokalDesk.Core.Input;

/// <summary>
/// Eine physische Taste. Normalerweise als Scancode (Set 1), bei Extended-Tasten mit E0-Präfix.
/// Zwei Tasten (Pause, NumLock) haben mehrdeutige Scancodes und laufen über den virtuellen Code.
/// </summary>
public readonly record struct KeyDef(ushort ScanCode, bool Extended, ushort VirtualKey = 0);

/// <summary>
/// Übersetzt KeyboardEvent.code in Scancodes. Weil nur die Position der Taste übertragen wird,
/// entscheidet das Tastaturlayout des gesteuerten PCs, welches Zeichen entsteht.
/// </summary>
public static class KeyMap
{
    private static readonly Dictionary<string, KeyDef> Map = Build();

    public static int Count => Map.Count;

    public static IEnumerable<string> Codes => Map.Keys;

    public static bool TryGet(string? code, out KeyDef key)
    {
        if (code is null)
        {
            key = default;
            return false;
        }

        return Map.TryGetValue(code, out key);
    }

    private static Dictionary<string, KeyDef> Build()
    {
        var map = new Dictionary<string, KeyDef>(StringComparer.Ordinal);

        void Add(string code, ushort scan) => map.Add(code, new KeyDef(scan, false));
        void Ext(string code, ushort scan) => map.Add(code, new KeyDef(scan, true));

        Add("Escape", 0x01);
        Add("Digit1", 0x02);
        Add("Digit2", 0x03);
        Add("Digit3", 0x04);
        Add("Digit4", 0x05);
        Add("Digit5", 0x06);
        Add("Digit6", 0x07);
        Add("Digit7", 0x08);
        Add("Digit8", 0x09);
        Add("Digit9", 0x0A);
        Add("Digit0", 0x0B);
        Add("Minus", 0x0C);
        Add("Equal", 0x0D);
        Add("Backspace", 0x0E);
        Add("Tab", 0x0F);
        Add("KeyQ", 0x10);
        Add("KeyW", 0x11);
        Add("KeyE", 0x12);
        Add("KeyR", 0x13);
        Add("KeyT", 0x14);
        Add("KeyY", 0x15);
        Add("KeyU", 0x16);
        Add("KeyI", 0x17);
        Add("KeyO", 0x18);
        Add("KeyP", 0x19);
        Add("BracketLeft", 0x1A);
        Add("BracketRight", 0x1B);
        Add("Enter", 0x1C);
        Add("ControlLeft", 0x1D);
        Add("KeyA", 0x1E);
        Add("KeyS", 0x1F);
        Add("KeyD", 0x20);
        Add("KeyF", 0x21);
        Add("KeyG", 0x22);
        Add("KeyH", 0x23);
        Add("KeyJ", 0x24);
        Add("KeyK", 0x25);
        Add("KeyL", 0x26);
        Add("Semicolon", 0x27);
        Add("Quote", 0x28);
        Add("Backquote", 0x29);
        Add("ShiftLeft", 0x2A);
        Add("Backslash", 0x2B);
        Add("KeyZ", 0x2C);
        Add("KeyX", 0x2D);
        Add("KeyC", 0x2E);
        Add("KeyV", 0x2F);
        Add("KeyB", 0x30);
        Add("KeyN", 0x31);
        Add("KeyM", 0x32);
        Add("Comma", 0x33);
        Add("Period", 0x34);
        Add("Slash", 0x35);
        Add("ShiftRight", 0x36);
        Add("NumpadMultiply", 0x37);
        Add("AltLeft", 0x38);
        Add("Space", 0x39);
        Add("CapsLock", 0x3A);
        Add("F1", 0x3B);
        Add("F2", 0x3C);
        Add("F3", 0x3D);
        Add("F4", 0x3E);
        Add("F5", 0x3F);
        Add("F6", 0x40);
        Add("F7", 0x41);
        Add("F8", 0x42);
        Add("F9", 0x43);
        Add("F10", 0x44);
        Add("ScrollLock", 0x46);
        Add("Numpad7", 0x47);
        Add("Numpad8", 0x48);
        Add("Numpad9", 0x49);
        Add("NumpadSubtract", 0x4A);
        Add("Numpad4", 0x4B);
        Add("Numpad5", 0x4C);
        Add("Numpad6", 0x4D);
        Add("NumpadAdd", 0x4E);
        Add("Numpad1", 0x4F);
        Add("Numpad2", 0x50);
        Add("Numpad3", 0x51);
        Add("Numpad0", 0x52);
        Add("NumpadDecimal", 0x53);
        Add("IntlBackslash", 0x56);
        Add("F11", 0x57);
        Add("F12", 0x58);
        Add("F13", 0x64);
        Add("F14", 0x65);
        Add("F15", 0x66);
        Add("F16", 0x67);
        Add("F17", 0x68);
        Add("F18", 0x69);
        Add("F19", 0x6A);
        Add("F20", 0x6B);
        Add("F21", 0x6C);
        Add("F22", 0x6D);
        Add("F23", 0x6E);
        Add("F24", 0x76);
        Add("IntlRo", 0x73);
        Add("IntlYen", 0x7D);

        Ext("NumpadEnter", 0x1C);
        Ext("ControlRight", 0x1D);
        Ext("NumpadDivide", 0x35);
        Ext("PrintScreen", 0x37);
        Ext("AltRight", 0x38);
        Ext("Home", 0x47);
        Ext("ArrowUp", 0x48);
        Ext("PageUp", 0x49);
        Ext("ArrowLeft", 0x4B);
        Ext("ArrowRight", 0x4D);
        Ext("End", 0x4F);
        Ext("ArrowDown", 0x50);
        Ext("PageDown", 0x51);
        Ext("Insert", 0x52);
        Ext("Delete", 0x53);
        Ext("MetaLeft", 0x5B);
        Ext("MetaRight", 0x5C);
        Ext("ContextMenu", 0x5D);
        Ext("MediaTrackPrevious", 0x10);
        Ext("MediaTrackNext", 0x19);
        Ext("AudioVolumeMute", 0x20);
        Ext("MediaPlayPause", 0x22);
        Ext("MediaStop", 0x24);
        Ext("AudioVolumeDown", 0x2E);
        Ext("AudioVolumeUp", 0x30);

        // Scancode 0x45 ist historisch doppelt belegt (Pause und NumLock). Der virtuelle Code
        // ist hier eindeutig und bei diesen beiden Tasten vom Layout unabhängig.
        map.Add("Pause", new KeyDef(0, false, 0x13));
        map.Add("NumLock", new KeyDef(0, false, 0x90));

        return map;
    }
}
