using System.Windows;
using System.Windows.Threading;
using Iperf3Gui.Core;

namespace Iperf3Gui;

public partial class App : Application
{
    bool _handlingException;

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

    void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (_handlingException || e.Exception is OutOfMemoryException or StackOverflowException)
            return;
        _handlingException = true;
        try
        {
            MessageBox.Show(e.Exception.Message, "iperf3 GUI – unerwarteter Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }
        finally
        {
            _handlingException = false;
        }
    }
}
