namespace StandUpClock;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--self-test")
        {
            ApplicationConfiguration.Initialize();
            return SelfTest.Run(args.Length > 1 ? args[1] : null);
        }

        // Single instance; a second launch just exits quietly (never show a dialog).
        using var mutex = new Mutex(true, @"Local\StandUpClock.SingleInstance", out bool first);
        if (!first) return 0;

        // Never let an exception surface as a dialog box: log it and keep running.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error("ui thread", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("fatal", (Exception)e.ExceptionObject);

        ApplicationConfiguration.Initialize();
        if (System.Windows.Application.Current == null)
            _ = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };

        Application.Run(new TrayAppContext());
        System.Windows.Application.Current?.Shutdown();
        return 0;
    }
}
