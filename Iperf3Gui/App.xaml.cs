using System.Windows;
using System.Windows.Threading;
using Iperf3Gui.Core;

namespace Iperf3Gui;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Erhöhter Hilfsaufruf: nur Firewall-Regel anlegen, keine Oberfläche
        if (e.Args.Length > 0 && e.Args[0] == Firewall.Switch)
        {
            Shutdown(Firewall.RunElevated(e.Args));
            return;
        }

        DispatcherUnhandledException += OnUnhandledException;
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "iperf3 GUI – unerwarteter Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
