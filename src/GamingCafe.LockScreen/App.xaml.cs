using System;
using System.Threading;
using System.Windows;

namespace GamingCafe.LockScreen;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Enforce single instance per interactive Windows session
        _singleInstanceMutex = new Mutex(true, "Local\\GamingCafe_LockScreen_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            Shutdown(0);
            return;
        }

        base.OnStartup(e);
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
