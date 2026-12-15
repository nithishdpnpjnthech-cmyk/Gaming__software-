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
        if (e.Args.Length > 0)
        {
            // Never accidentally start a real lock screen for an unknown development option.
            StartupUri = null;
            if (e.Args.Length != 1 || e.Args[0] != "--preview") { Shutdown(2); return; }
            base.OnStartup(e);
            var preview = new MainWindow(preview: true);
            MainWindow = preview;
            preview.Show();
            return;
        }
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        // Enforce single instance per interactive Windows session
        _singleInstanceMutex = new Mutex(true, "Local\\GamingCafe_LockScreen_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            Services.CompanionDiagnostics.Record("Startup", "another Lock Screen already runs in this session; this instance exited");
            Shutdown(0);
            return;
        }
        Services.CompanionDiagnostics.Record("Startup",
            $"Lock Screen {typeof(App).Assembly.GetName().Version} started in Windows session {System.Diagnostics.Process.GetCurrentProcess().SessionId}");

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
