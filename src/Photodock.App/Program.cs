using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;

namespace Photodock.App;

/// <summary>Single instance: a second start (for example from a toast) hands its arguments to the running window.</summary>
public static partial class Program
{
    private const string InstanceKey = "Photodock.App";

    [STAThread]
    private static int Main()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write(e.ExceptionObject);
        WinRT.ComWrappersSupport.InitializeComWrappers();
        UseTestLanguage();
        var main = AppInstance.FindOrRegisterForKey(InstanceKey);
        if (!main.IsCurrent)
        {
            var args = AppInstance.GetCurrent().GetActivatedEventArgs();
            AllowSetForegroundWindow((int)main.ProcessId);
            // The redirect is a cross-process COM call; run it off this STA thread.
            Task.Run(() => main.RedirectActivationToAsync(args).AsTask()).Wait();
            return 0;
        }

        main.Activated += (_, args) => App.OnRedirected(args);
        Microsoft.UI.Xaml.Application.Start(p =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App();
        });
        return 0;
    }

    /// <summary>PHOTODOCK_LANG (for example "en-US") replaces the Windows display language in development test runs.</summary>
    private static void UseTestLanguage()
    {
        if (Environment.GetEnvironmentVariable("PHOTODOCK_LANG") is not { Length: > 0 } language) return;
        Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = language;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture =
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(language);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
