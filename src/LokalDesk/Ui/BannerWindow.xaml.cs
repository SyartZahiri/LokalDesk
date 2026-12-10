using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using static LokalDesk.Native.NativeMethods;

namespace LokalDesk.Ui;

/// <summary>Das Banner am oberen Bildschirmrand: wer gerade steuert, und der Knopf zum Beenden.</summary>
public partial class BannerWindow : Window
{
    private readonly Action _end;

    public BannerWindow(string name, string? hotkeyText, Action end)
    {
        InitializeComponent();
        _end = end;
        MessageText.Text = $"{name} steuert diesen PC";
        HotkeyText.Text = hotkeyText is null ? string.Empty : $"Sofort beenden: {hotkeyText}";
        HotkeyText.Visibility = hotkeyText is null ? Visibility.Collapsed : Visibility.Visible;

        SourceInitialized += (_, _) =>
        {
            // Das Banner nimmt dem Fenster, in dem gerade gearbeitet wird, nicht den Fokus weg
            // und taucht weder in der Taskleiste noch bei Alt+Tab auf.
            var handle = new WindowInteropHelper(this).Handle;
            var style = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(handle, GWL_EXSTYLE, new IntPtr(style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
        };

        Loaded += (_, _) =>
        {
            Left = Math.Max(0, (SystemParameters.PrimaryScreenWidth - ActualWidth) / 2);
            Top = 0;
        };
    }

    private void EndButton_Click(object sender, RoutedEventArgs e) => _end();

    private void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Das Banner lässt sich zur Seite ziehen, falls es etwas verdeckt.
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
        }
    }
}
