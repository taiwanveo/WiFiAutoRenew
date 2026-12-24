using WiFiAutoRenew.Core;

namespace WiFiAutoRenew.App;

internal static class Program
{
    private const string InstanceName = @"Local\WiFiAutoRenew.SingleInstance";
    private const string ActivateName = @"Local\WiFiAutoRenew.Activate";

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(initiallyOwned: true, InstanceName, out var isFirst);
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateName);
        if (!isFirst)
        {
            // 已在執行：請既有的執行個體開啟設定視窗，自己直接結束。
            activate.Set();
            return;
        }

        ApplicationConfiguration.Initialize();

        var dataDirectory = ConfigurationManager.DefaultDataDirectory;
        var redactor = new SensitiveDataRedactor();
        var log = new LogManager(Path.Combine(dataDirectory, "logs"), redactor);

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => log.Error($"Unhandled UI Error ({e.Exception.GetType().Name})");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Error($"Fatal Error ({e.ExceptionObject.GetType().Name})");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            log.Error($"Unobserved Task Error ({e.Exception.InnerException?.GetType().Name})");
            e.SetObserved();
        };

        // 會建立隱藏控制項，必須排在 SetUnhandledExceptionMode 之後。
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

        using var context = new MainApplicationContext(dataDirectory, redactor, log, activate);
        Application.Run(context);
        GC.KeepAlive(mutex);
    }
}
