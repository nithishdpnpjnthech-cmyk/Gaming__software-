using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace GamingCafe.LockScreen;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        // Enforce single instance per interactive Windows session
        _singleInstanceMutex = new Mutex(true, "Local\\GamingCafe_LockScreen_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            Shutdown(0);
            return;
        }

        base.OnStartup(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash("DispatcherUnhandledException", e.Exception);
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            LogCrash("DomainUnhandledException", ex);
    }

    private static void LogCrash(string kind, Exception ex)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GamingCafe", "logs");
            Directory.CreateDirectory(dir);
            var line = $"[{DateTime.UtcNow:o}] {kind}: {ex}\r\n";
            File.AppendAllText(Path.Combine(dir, "lockscreen-errors.log"), line);
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch
        {
            // Ignore mutex release errors on shutdown
        }
        base.OnExit(e);
    }
}
