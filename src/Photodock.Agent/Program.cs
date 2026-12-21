using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Photodock.Core;

namespace Photodock.Agent;

/// <summary>Background agent: watches for phones and shows a toast when one has new photos.</summary>
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"crash: {e.ExceptionObject}");
        using var single = new Mutex(true, AppPaths.AgentMutex, out var first);
        // A second agent has nothing to do: toast clicks go to the running agent's notification server.
        if (!first) return;

        AppNotificationManager.Default.NotificationInvoked += (_, args) => Toasts.OnInvoked(args.Arguments);
        // The package brings its own name and icon.
        if (AppPaths.PackageFamily is not null) AppNotificationManager.Default.Register();
        else AppNotificationManager.Default.Register(Strings.Get("AppName"), new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Photodock-256.png")));

        // Started by a click on a toast that outlived the previous agent.
        if (AppInstance.GetCurrent().GetActivatedEventArgs() is { Kind: ExtendedActivationKind.AppNotification } activation)
            Toasts.OnInvoked(((AppNotificationActivatedEventArgs)activation.Data).Arguments);

        ApplicationConfiguration.Initialize();
        // Exceptions on the UI thread end the agent and reach the handler above instead of a Windows Forms dialog.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        // AgentContext needs it before Application.Run installs one.
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        Application.Run(new AgentContext());
    }
}
