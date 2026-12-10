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
        using var single = new Mutex(true, AppPaths.AgentMutex, out var first);
        // A second agent has nothing to do: toast clicks go to the running agent's notification server.
        if (!first) return;

        AppNotificationManager.Default.NotificationInvoked += (_, args) => Toasts.OnInvoked(args.Arguments);
        AppNotificationManager.Default.Register(Strings.Get("AppName"), new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Photodock-256.png")));

        // Started by a click on a toast that outlived the previous agent.
        if (AppInstance.GetCurrent().GetActivatedEventArgs() is { Kind: ExtendedActivationKind.AppNotification } activation)
            Toasts.OnInvoked(((AppNotificationActivatedEventArgs)activation.Data).Arguments);

        ApplicationConfiguration.Initialize();
        Application.Run(new AgentContext());
    }
}
