using System.Diagnostics;
using Photodock.Core;
using Windows.ApplicationModel;

namespace Photodock.App;

public enum AgentState { On, Off, BlockedByWindows }

/// <summary>
/// Turns the background agent on and off. In the package the Windows startup task holds the state, so this app and the
/// Windows startup settings always agree; the unpackaged development build keeps it in its own settings.
/// </summary>
internal static class AgentControl
{
    // TaskId in Package.appxmanifest.
    private const string StartupTaskId = "PhotodockAgent";
    private const string DevSetting = "agent";

    public static async Task<AgentState> StateAsync()
    {
        if (AppPaths.PackageFamily is null) return App.Catalog.GetSetting(DevSetting) == "off" ? AgentState.Off : AgentState.On;
        return (await Task.Run(() => StartupTask.GetAsync(StartupTaskId).AsTask())).State switch
        {
            StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy => AgentState.On,
            StartupTaskState.Disabled => AgentState.Off,
            _ => AgentState.BlockedByWindows,
        };
    }

    // One change at a time: a quick off, on, off must end with the last one.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Returns the state after the change; Windows may refuse to turn the task on again.</summary>
    public static async Task<AgentState> SetAsync(bool on)
    {
        await Gate.WaitAsync();
        try
        {
            if (AppPaths.PackageFamily is null) App.Catalog.SetSetting(DevSetting, on ? "on" : "off");
            else
            {
                var task = await Task.Run(() => StartupTask.GetAsync(StartupTaskId).AsTask());
                if (on) await task.RequestEnableAsync();
                else task.Disable();
            }
            var state = await StateAsync();
            if (state == AgentState.On) await StartAsync();
            else await StopAsync();
            return state;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task StartIfEnabledAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (await StateAsync() == AgentState.On) await StartAsync("--app");
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Ends when the agent can be stopped again, so a stop right after it is not missed.</summary>
    /// <param name="arguments">SignInStart.AppArgument leaves an agent that the user closed alone.</param>
    private static async Task StartAsync(string arguments = "")
    {
        if (IsRunning) return;
        var exe = Path.Combine(AppContext.BaseDirectory, AppPaths.AgentExe);
        if (!File.Exists(exe)) return;
        using var agent = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false });
        await WaitAsync(() => agent is null or { HasExited: true } || Signal(set: false));
    }

    /// <summary>Ends when the agent is gone, because it holds its mutex for a moment after the signal.</summary>
    private static async Task StopAsync()
    {
        if (!IsRunning) return;
        // An agent that is just starting has the mutex but no stop event yet.
        await WaitAsync(() => !IsRunning || Signal(set: true));
        await WaitAsync(() => !IsRunning);
    }

    private static bool IsRunning
    {
        get
        {
            if (!Mutex.TryOpenExisting(AppPaths.AgentMutex, out var running)) return false;
            running.Dispose();
            return true;
        }
    }

    private static bool Signal(bool set)
    {
        if (!EventWaitHandle.TryOpenExisting(AppPaths.AgentStopEvent, out var stop)) return false;
        if (set) stop.Set();
        stop.Dispose();
        return true;
    }

    /// <summary>Gives up after 10 seconds.</summary>
    private static async Task WaitAsync(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++) await Task.Delay(100);
    }
}
