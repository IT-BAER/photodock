using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Photodock.Core;

namespace Photodock.Agent;

/// <summary>Background agent: watches for phones and shows a toast when one has new photos.</summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"crash: {e.ExceptionObject}");
        using var single = new Mutex(true, AppPaths.AgentMutex, out var first);
        // A second agent has nothing to do: toast clicks go to the running agent's notification server.
        if (!first) return;

        AppNotificationManager.Default.NotificationInvoked += (_, e) => Toasts.OnInvoked(e.Arguments);
        // The package brings its own name and icon.
        if (AppPaths.PackageFamily is not null) AppNotificationManager.Default.Register();
        else AppNotificationManager.Default.Register(Strings.Get("AppName"), new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Photodock-256.png")));

        // Started by a click on a toast that outlived the previous agent.
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        if (activation is { Kind: ExtendedActivationKind.AppNotification })
            Toasts.OnInvoked(((AppNotificationActivatedEventArgs)activation.Data).Arguments);

        ApplicationConfiguration.Initialize();
        // Exceptions on the UI thread end the agent and reach the handler above instead of a Windows Forms dialog.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        // AgentContext needs it before Application.Run installs one.
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        if (AppPaths.PackageFamily is not null)
        {
            // The startup task has its turn minutes after the background task.
            if ((activation is { Kind: ExtendedActivationKind.StartupTask } || args.Contains(SignInStart.AppArgument)) && SignInStart.WasClosed()) return;
            SignInStart.Serve();
            if (args.Contains(SignInStart.Argument) && !SignInStart.IsWanted())
            {
                // Windows still calls the task in this process; without an answer it would count as failed.
                single.Dispose();
                using var end = new System.Windows.Forms.Timer { Interval = 10_000, Enabled = true };
                end.Tick += (_, _) => Application.ExitThread();
                Application.Run();
                return;
            }
            SignInStart.ForgetClosed();
            SignInStart.Register();
        }
        Log.Write(args.Contains(SignInStart.Argument) ? "started by the sign-in task" : $"started ({activation?.Kind})");
        Application.Run(new AgentContext());
    }
}
