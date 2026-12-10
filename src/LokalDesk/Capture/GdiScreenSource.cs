using System.Runtime.InteropServices;
using LokalDesk.Core.Transport;
using static LokalDesk.Native.NativeMethods;

namespace LokalDesk.Capture;

/// <summary>
/// Nimmt den Hauptmonitor samt Mauszeiger mit GDI auf. Zwei Puffer wechseln sich ab: der eine
/// hält das zuletzt gelieferte Bild, in den anderen wird neu aufgenommen. Sind beide gleich,
/// hat sich nichts geändert und es wird nichts gesendet.
///
/// Weil die App Per-Monitor-DPI-aware ist, sind alle Masse hier echte Pixel.
/// </summary>
internal sealed unsafe class GdiScreenSource : IScreenSource
{
    private readonly IntPtr[] _bitmaps = new IntPtr[2];
    private readonly IntPtr[] _bits = new IntPtr[2];
    private IntPtr _screenDc;
    private IntPtr _memoryDc;
    private IntPtr _originalBitmap;
    private int _current;
    private int _width;
    private int _height;
    private bool _hasPrevious;
    private bool _disposed;

    public bool TryCapture(bool force, out ScreenFrame frame)
    {
        frame = default;
        if (_disposed)
        {
            return false;
        }

        var width = GetSystemMetrics(SM_CXSCREEN);
        var height = GetSystemMetrics(SM_CYSCREEN);
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        if (width != _width || height != _height)
        {
            // Auflösung oder Skalierung hat sich geändert.
            Release();
            if (!Allocate(width, height))
            {
                Release();
                return false;
            }
        }

        SelectObject(_memoryDc, _bitmaps[_current]);

        // Schlägt fehl, solange Windows den sicheren Desktop zeigt (UAC-Abfrage, Sperrbildschirm).
        if (!BitBlt(_memoryDc, 0, 0, width, height, _screenDc, 0, 0, SRCCOPY | CAPTUREBLT))
        {
            return false;
        }

        DrawCursor();
        GdiFlush();

        var byteCount = width * height * 4;
        if (!force && _hasPrevious)
        {
            var now = new ReadOnlySpan<byte>((void*)_bits[_current], byteCount);
            var before = new ReadOnlySpan<byte>((void*)_bits[_current ^ 1], byteCount);
            if (now.SequenceEqual(before))
            {
                return false;
            }
        }

        frame = new ScreenFrame(_bits[_current], width, height, width * 4);
        _current ^= 1;
        _hasPrevious = true;
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Release();
    }

    private bool Allocate(int width, int height)
    {
        _screenDc = CreateDCW("DISPLAY", null, null, IntPtr.Zero);
        if (_screenDc == IntPtr.Zero)
        {
            return false;
        }

        _memoryDc = CreateCompatibleDC(_screenDc);
        if (_memoryDc == IntPtr.Zero)
        {
            return false;
        }

        var header = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // negativ = Zeilen von oben nach unten
            biPlanes = 1,
            biBitCount = 32,
            biCompression = BI_RGB,
        };

        for (var i = 0; i < 2; i++)
        {
            _bitmaps[i] = CreateDIBSection(_screenDc, ref header, DIB_RGB_COLORS, out _bits[i], IntPtr.Zero, 0);
            if (_bitmaps[i] == IntPtr.Zero || _bits[i] == IntPtr.Zero)
            {
                return false;
            }
        }

        _originalBitmap = SelectObject(_memoryDc, _bitmaps[0]);
        _width = width;
        _height = height;
        _current = 0;
        _hasPrevious = false;
        return true;
    }

    private void Release()
    {
        if (_memoryDc != IntPtr.Zero)
        {
            if (_originalBitmap != IntPtr.Zero)
            {
                SelectObject(_memoryDc, _originalBitmap);
            }

            DeleteDC(_memoryDc);
        }

        for (var i = 0; i < 2; i++)
        {
            if (_bitmaps[i] != IntPtr.Zero)
            {
                DeleteObject(_bitmaps[i]);
            }

            _bitmaps[i] = IntPtr.Zero;
            _bits[i] = IntPtr.Zero;
        }

        if (_screenDc != IntPtr.Zero)
        {
            DeleteDC(_screenDc);
        }

        _screenDc = IntPtr.Zero;
        _memoryDc = IntPtr.Zero;
        _originalBitmap = IntPtr.Zero;
        _width = 0;
        _height = 0;
        _hasPrevious = false;
    }

    /// <summary>BitBlt nimmt den Mauszeiger nicht mit auf, deshalb wird er hier dazugezeichnet.</summary>
    private void DrawCursor()
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref info) || (info.flags & CURSOR_SHOWING) == 0 || info.hCursor == IntPtr.Zero)
        {
            return;
        }

        if (!GetIconInfo(info.hCursor, out var icon))
        {
            return;
        }

        try
        {
            DrawIconEx(_memoryDc, info.ptScreenPos.X - icon.xHotspot, info.ptScreenPos.Y - icon.yHotspot,
                info.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
        }
        finally
        {
            if (icon.hbmMask != IntPtr.Zero)
            {
                DeleteObject(icon.hbmMask);
            }

            if (icon.hbmColor != IntPtr.Zero)
            {
                DeleteObject(icon.hbmColor);
            }
        }
    }
}
