using System.Windows;
using System.Windows.Threading;

namespace LokalDesk;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandledException;
        base.OnStartup(e);
    }

    /// <summary>
    /// Bei einem unerwarteten Fehler wird die App geschlossen statt in einem unklaren Zustand
    /// weiterzulaufen. Mit dem Prozess enden Server, Sitzung und Eingaben.
    /// </summary>
    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        (MainWindow as MainWindow)?.EmergencyStop();
        MessageBox.Show(
            "LokalDesk ist auf einen unerwarteten Fehler gestossen und wird geschlossen. Eine laufende Sitzung wurde beendet.\n\n" + e.Exception.Message,
            "LokalDesk", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }
}
