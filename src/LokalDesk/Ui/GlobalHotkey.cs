using System.Windows;
using System.Windows.Interop;
using static LokalDesk.Native.NativeMethods;

namespace LokalDesk.Ui;

/// <summary>
/// Der Hotkey zum sofortigen Beenden. Er gilt systemweit, aber nur solange LokalDesk läuft.
/// Ist die erste Kombination schon von einem anderen Programm belegt, wird die nächste versucht.
/// </summary>
internal sealed class GlobalHotkey : IDisposable
{
    private const int HotkeyId = 0x4C44;
    private const uint VK_F8 = 0x77;
    private const uint VK_F9 = 0x78;

    private static readonly (uint Modifiers, uint Key, string Text)[] Candidates =
    {
        (MOD_CONTROL | MOD_ALT, VK_F9, "Strg+Alt+F9"),
        (MOD_CONTROL | MOD_SHIFT, VK_F9, "Strg+Umschalt+F9"),
        (MOD_CONTROL | MOD_ALT, VK_F8, "Strg+Alt+F8"),
        (MOD_CONTROL | MOD_SHIFT, VK_F8, "Strg+Umschalt+F8"),
    };

    private readonly HwndSource _source;
    private readonly Action _pressed;
    private bool _disposed;

    private GlobalHotkey(HwndSource source, Action pressed, string text)
    {
        _source = source;
        _pressed = pressed;
        DisplayText = text;
        _source.AddHook(WndProc);
    }

    public string DisplayText { get; }

    public static GlobalHotkey? TryRegister(Window window, Action pressed)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var source = HwndSource.FromHwnd(handle);
        if (handle == IntPtr.Zero || source is null)
        {
            return null;
        }

        foreach (var (modifiers, key, text) in Candidates)
        {
            if (RegisterHotKey(handle, HotkeyId, modifiers | MOD_NOREPEAT, key))
            {
                return new GlobalHotkey(source, pressed, text);
            }
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _source.RemoveHook(WndProc);
        UnregisterHotKey(_source.Handle, HotkeyId);
    }

    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            _pressed();
        }

        return IntPtr.Zero;
    }
}
