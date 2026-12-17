using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using BassCoach.Core.Storage;
using BassCoach.Desktop.Audio;
using BassCoach.Presentation;

namespace BassCoach.Desktop;

public partial class App : Application
{
    private MainViewModel? _main;
    private DispatcherTimer? _timer;
    private Mutex? _singleInstance;
    private bool _showingError;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Error(args.ExceptionObject);

        // Two copies would overwrite each other's progress and fight over the audio device.
        _singleInstance = new Mutex(initiallyOwned: false, @"Local\BassCoach.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            ActivateRunningCopy();
            Shutdown();
            return;
        }

        try
        {
            StartApp();
        }
        catch (Exception ex)
        {
            // Without a window there is nothing to keep running: say so and leave, instead of lingering invisibly.
            Log.Error(ex);
            MessageBox.Show($"Bass Coach could not start.\n\n{ex.Message}\n\nDetails were saved to:\n{Log.FilePath}",
                "Bass Coach", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void StartApp()
    {
        string dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BassCoach");
        var services = new AppServices(
            new NAudioService(),
            new JsonFileStore<AppSettings>(Path.Combine(dataDirectory, "settings.json")),
            new JsonFileStore<PracticeStats>(Path.Combine(dataDirectory, "stats.json")),
            log: Log.Error);

        _main = new MainViewModel(services);
        var window = new MainWindow { DataContext = _main };
        window.Show();
        DispatcherUnhandledException += OnUnhandledException;

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => _main.Tick();
        _timer.Start();

        if (services.StartupNotice.Length > 0)
            MessageBox.Show(window, services.StartupNotice, "Bass Coach", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        Log.Error(args.Exception);
        args.Handled = true;
        if (_showingError) return; // a repeating error must not pile up message boxes
        _showingError = true;
        try
        {
            MessageBox.Show(
                $"Something unexpected happened, but Bass Coach is still running.\n\nIf it keeps happening, send this file to the developer:\n{Log.FilePath}",
                "Bass Coach", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _showingError = false; }
    }

    private static void ActivateRunningCopy()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            foreach (var other in Process.GetProcessesByName(current.ProcessName))
            {
                using (other)
                {
                    if (other.Id == current.Id || other.SessionId != current.SessionId || other.MainWindowHandle == IntPtr.Zero) continue;
                    if (IsIconic(other.MainWindowHandle)) ShowWindow(other.MainWindowHandle, ShowRestore);
                    SetForegroundWindow(other.MainWindowHandle);
                }
            }
        }
        catch (Exception ex) { Log.Error(ex); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _timer?.Stop();
        _main?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private const int ShowRestore = 9;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);
}
