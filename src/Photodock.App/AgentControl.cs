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
        return (await StartupTask.GetAsync(StartupTaskId)).State switch
        {
            StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy => AgentState.On,
            StartupTaskState.Disabled => AgentState.Off,
            _ => AgentState.BlockedByWindows,
        };
    }

    /// <summary>Returns the state after the change; Windows may refuse to turn the task on again.</summary>
    public static async Task<AgentState> SetAsync(bool on)
    {
        if (AppPaths.PackageFamily is null) App.Catalog.SetSetting(DevSetting, on ? "on" : "off");
        else
        {
            var task = await StartupTask.GetAsync(StartupTaskId);
            if (on) await task.RequestEnableAsync();
            else task.Disable();
        }
        var state = await StateAsync();
        if (state == AgentState.On) await StartAsync();
        else Stop();
        return state;
    }

    private static bool _stopping;

    public static async Task StartIfEnabledAsync()
    {
        if (await StateAsync() == AgentState.On) await StartAsync();
    }

    private static async Task StartAsync()
    {
        // An agent that was just told to stop still holds the mutex for a moment.
        for (var i = 0; i < 50 && _stopping && Mutex.TryOpenExisting(AppPaths.AgentMutex, out var ending); i++)
        {
            ending.Dispose();
            await Task.Delay(100);
        }
        _stopping = false;
        if (Mutex.TryOpenExisting(AppPaths.AgentMutex, out var running))
        {
            running.Dispose();
            return;
        }
        var exe = Path.Combine(AppContext.BaseDirectory, AppPaths.AgentExe);
        if (File.Exists(exe)) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false });
    }

    private static void Stop()
    {
        if (!EventWaitHandle.TryOpenExisting(AppPaths.AgentStopEvent, out var stop)) return;
        stop.Set();
        stop.Dispose();
        _stopping = true;
    }
}
