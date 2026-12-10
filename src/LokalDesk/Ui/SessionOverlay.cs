using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using static LokalDesk.Native.NativeMethods;

namespace LokalDesk.Ui;

/// <summary>
/// Macht eine laufende Sitzung unübersehbar: ein farbiger Rahmen um den ganzen Hauptmonitor
/// und das Banner mit «Beenden». Der Rahmen besteht aus vier schmalen Fenstern an den Rändern,
/// die immer zuoberst liegen und Mausklicks durchlassen.
/// </summary>
internal sealed class SessionOverlay
{
    private const double Thickness = 6;
    private static readonly Brush FrameBrush = CreateBrush();
    private readonly List<Window> _windows = new();

    public void Show(string name, string? hotkeyText, Action end)
    {
        Hide();

        var width = SystemParameters.PrimaryScreenWidth;
        var height = SystemParameters.PrimaryScreenHeight;
        AddEdge(0, 0, width, Thickness);
        AddEdge(0, height - Thickness, width, Thickness);
        AddEdge(0, Thickness, Thickness, height - (2 * Thickness));
        AddEdge(width - Thickness, Thickness, Thickness, height - (2 * Thickness));

        var banner = new BannerWindow(name, hotkeyText, end);
        _windows.Add(banner);
        banner.Show();
    }

    public void Hide()
    {
        foreach (var window in _windows)
        {
            window.Close();
        }

        _windows.Clear();
    }

    private void AddEdge(double left, double top, double width, double height)
    {
        var edge = new Window
        {
            Title = "LokalDesk – Rahmen",
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            Focusable = false,
            IsHitTestVisible = false,
            Background = FrameBrush,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = left,
            Top = top,
            Width = width,
            Height = height,
            MinWidth = 0,
            MinHeight = 0,
        };

        edge.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(edge).Handle;
            var style = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(handle, GWL_EXSTYLE,
                new IntPtr(style | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
        };

        _windows.Add(edge);
        edge.Show();
    }

    private static Brush CreateBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0x4C, 0xC2, 0xFF));
        brush.Freeze();
        return brush;
    }
}
