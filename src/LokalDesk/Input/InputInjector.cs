using System.Runtime.InteropServices;
using LokalDesk.Core.Input;
using static LokalDesk.Native.NativeMethods;

namespace LokalDesk.Input;

/// <summary>
/// Führt Maus- und Tastatureingaben mit SendInput aus. Tasten gehen als Scancodes hinaus,
/// damit das Layout des PCs entscheidet und nicht das des Browsers. Was gedrückt ist, wird
/// mitgeführt, damit am Ende der Sitzung nichts hängen bleibt.
///
/// Solange <see cref="Enabled"/> false ist, wird nichts ausgeführt. Die App schaltet das nur
/// für die Dauer einer bestätigten Sitzung ein.
/// </summary>
internal sealed class InputInjector : IInputSink
{
    private static readonly int InputSize = Marshal.SizeOf<INPUT>();
    private readonly object _gate = new();
    private readonly HashSet<string> _keysDown = new(StringComparer.Ordinal);
    private readonly HashSet<int> _buttonsDown = new();
    private bool _enabled;

    public bool Enabled
    {
        get
        {
            lock (_gate)
            {
                return _enabled;
            }
        }

        set
        {
            lock (_gate)
            {
                if (!value)
                {
                    ReleaseAllCore();
                }

                _enabled = value;
            }
        }
    }

    public void Handle(InputEvent input)
    {
        lock (_gate)
        {
            if (!_enabled)
            {
                return;
            }

            switch (input.Kind)
            {
                case InputKind.MouseMove:
                    Move(input.X, input.Y);
                    break;
                case InputKind.MouseDown:
                    Move(input.X, input.Y);
                    if (_buttonsDown.Add(input.Button))
                    {
                        Button(input.Button, down: true);
                    }

                    break;
                case InputKind.MouseUp:
                    Move(input.X, input.Y);
                    if (_buttonsDown.Remove(input.Button))
                    {
                        Button(input.Button, down: false);
                    }

                    break;
                case InputKind.Wheel:
                    Move(input.X, input.Y);
                    Wheel(input.DeltaX, input.DeltaY);
                    break;
                case InputKind.KeyDown:
                    if (input.Code is not null && KeyMap.TryGet(input.Code, out var downKey))
                    {
                        _keysDown.Add(input.Code);
                        Key(downKey, down: true);
                    }

                    break;
                case InputKind.KeyUp:
                    if (input.Code is not null && KeyMap.TryGet(input.Code, out var upKey) && _keysDown.Remove(input.Code))
                    {
                        Key(upKey, down: false);
                    }

                    break;
                case InputKind.ReleaseAll:
                    ReleaseAllCore();
                    break;
            }
        }
    }

    public void ReleaseAll()
    {
        lock (_gate)
        {
            ReleaseAllCore();
        }
    }

    private void ReleaseAllCore()
    {
        foreach (var code in _keysDown)
        {
            if (KeyMap.TryGet(code, out var key))
            {
                Key(key, down: false);
            }
        }

        _keysDown.Clear();

        foreach (var button in _buttonsDown)
        {
            Button(button, down: false);
        }

        _buttonsDown.Clear();
    }

    private static void Move(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            return;
        }

        // Absolute Koordinaten laufen bei SendInput von 0 bis 65535 über den Hauptmonitor,
        // unabhängig von Auflösung und Skalierung.
        var input = new INPUT { type = INPUT_MOUSE };
        input.U.mi.dx = (int)Math.Round(Math.Clamp(x, 0, 1) * 65535);
        input.U.mi.dy = (int)Math.Round(Math.Clamp(y, 0, 1) * 65535);
        input.U.mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE;
        Send(input);
    }

    private static void Button(int button, bool down)
    {
        var input = new INPUT { type = INPUT_MOUSE };
        switch (button)
        {
            case 0:
                input.U.mi.dwFlags = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP;
                break;
            case 1:
                input.U.mi.dwFlags = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP;
                break;
            case 2:
                input.U.mi.dwFlags = down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP;
                break;
            case 3:
                input.U.mi.dwFlags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP;
                input.U.mi.mouseData = XBUTTON1;
                break;
            case 4:
                input.U.mi.dwFlags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP;
                input.U.mi.mouseData = XBUTTON2;
                break;
            default:
                return;
        }

        Send(input);
    }

    private static void Wheel(int deltaX, int deltaY)
    {
        // Der Browser meldet rund 100 Einheiten pro Raste, Windows erwartet 120.
        // Nach unten scrollen ist im Browser positiv, unter Windows negativ.
        if (deltaY != 0)
        {
            var input = new INPUT { type = INPUT_MOUSE };
            input.U.mi.dwFlags = MOUSEEVENTF_WHEEL;
            input.U.mi.mouseData = unchecked((uint)Math.Clamp((int)Math.Round(-deltaY * 1.2), -2400, 2400));
            Send(input);
        }

        if (deltaX != 0)
        {
            var input = new INPUT { type = INPUT_MOUSE };
            input.U.mi.dwFlags = MOUSEEVENTF_HWHEEL;
            input.U.mi.mouseData = unchecked((uint)Math.Clamp((int)Math.Round(deltaX * 1.2), -2400, 2400));
            Send(input);
        }
    }

    private static void Key(KeyDef key, bool down)
    {
        var input = new INPUT { type = INPUT_KEYBOARD };
        if (key.VirtualKey != 0)
        {
            input.U.ki.wVk = key.VirtualKey;
            input.U.ki.dwFlags = down ? 0 : KEYEVENTF_KEYUP;
        }
        else
        {
            input.U.ki.wScan = key.ScanCode;
            input.U.ki.dwFlags = KEYEVENTF_SCANCODE
                                 | (key.Extended ? KEYEVENTF_EXTENDEDKEY : 0)
                                 | (down ? 0 : KEYEVENTF_KEYUP);
        }

        Send(input);
    }

    private static void Send(INPUT input)
    {
        // Rückgabewert 0 heisst: Windows hat die Eingabe verworfen, zum Beispiel weil ein
        // Fenster mit Administratorrechten im Vordergrund ist. Das ist eine bekannte Grenze.
        _ = SendInput(1, new[] { input }, InputSize);
    }
}
