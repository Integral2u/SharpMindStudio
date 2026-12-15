using System.Threading;
using System.Windows;

namespace SharpMind.Arcade;

public partial class App : Application
{
    private const string MutexName = "Local\\SharpMind.Arcade.SingleInstance";
    private Mutex? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        _singleInstance = new Mutex(
            initiallyOwned: true,
            name: MutexName,
            createdNew: out bool createdNew);

        if (!createdNew)
        {
            MessageBox.Show(
                "SharpMind Arcade is already running.",
                "SharpMind Arcade",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        base.OnStartup(e);
        var window = new MainWindow(e.Args);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _singleInstance?.ReleaseMutex();
        }
        catch
        {
            // The process may not own the mutex after an abnormal start.
        }

        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
