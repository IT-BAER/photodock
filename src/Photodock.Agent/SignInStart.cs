using Photodock.Core;
using System.Runtime.InteropServices;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Background;
using WinRT;

namespace Photodock.Agent;

/// <summary>
/// Starts the agent of the package right after sign-in. Windows runs startup tasks one after another and can wait 30 seconds
/// for each, so the startup task alone may come minutes late; it stays as the second way and holds the on/off state.
/// An agent that the user closed stays closed until the next sign-in: neither these two nor a start of the app bring it back.
/// </summary>
internal static class SignInStart
{
    /// <summary>Argument and class in Package.appxmanifest.</summary>
    public const string Argument = "--sign-in";
    /// <summary>Argument of the app when it starts the agent on its own, not because the user turned it on.</summary>
    public const string AppArgument = "--app";
    private static readonly Guid TaskClass = new("D10B4879-F29D-4BE1-B5CE-1C16886C4C6D");
    private const string TaskName = "PhotodockSignIn";
    private const string StartupTaskId = "PhotodockAgent";
    private static readonly TimeSpan SignInWindow = TimeSpan.FromMinutes(10);

    // Windows holds the factory only by its COM pointer.
    private static readonly Factory Server = new();

    /// <summary>Windows calls this class in the running agent; the thread needs a message loop.</summary>
    public static void Serve() => Marshal.ThrowExceptionForHR(CoRegisterClassObject(TaskClass, Server, 4 /* local server */, 1 /* multiple use */, out _));

    public static void Register()
    {
        try
        {
            if (BackgroundTaskRegistration.AllTasks.Values.Any(t => t.Name == TaskName)) return;
            // The builder of Windows itself refuses this trigger for a desktop app (0x80070032).
            var builder = new Microsoft.Windows.ApplicationModel.Background.BackgroundTaskBuilder { Name = TaskName };
            builder.SetTrigger(new SystemTrigger(SystemTriggerType.SessionConnected, oneShot: false));
            builder.SetTaskEntryPointClsid(TaskClass);
            builder.Register();
        }
        catch (Exception ex)
        {
            Log.Write($"sign-in start not registered: 0x{ex.HResult:X8} {ex.Message}");
        }
    }

    public static void Unregister()
    {
        try
        {
            foreach (var task in BackgroundTaskRegistration.AllTasks.Values.Where(t => t.Name == TaskName)) task.Unregister(cancelTask: false);
        }
        catch (Exception ex)
        {
            Log.Write($"sign-in start not removed: 0x{ex.HResult:X8} {ex.Message}");
        }
    }

    /// <summary>For a start by the background task. A session also connects long after sign-in.</summary>
    public static bool IsWanted()
    {
        try
        {
            var state = Task.Run(() => StartupTask.GetAsync(StartupTaskId).AsTask()).GetAwaiter().GetResult().State;
            if (state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy) return !WasClosed() && SignIn() is var (at, now) && now - at < SignInWindow.Ticks;
            Unregister();
        }
        catch (Exception ex)
        {
            Log.Write($"sign-in start gave up: {ex.Message}"); // The startup task follows.
        }
        return false;
    }

    private static string ClosedFile => Path.Combine(AppPaths.DataFolder, "agent.closed");

    /// <summary>Notes that the user closed the agent in this sign-in.</summary>
    public static void NoteClosed()
    {
        try
        {
            if (SignIn() is var (at, _)) File.WriteAllText(ClosedFile, $"{at}");
        }
        catch (Exception ex)
        {
            Log.Write($"closing not noted: {ex.Message}");
        }
    }

    /// <summary>The agent runs again, so a later start by the app is wanted too.</summary>
    public static void ForgetClosed()
    {
        try
        {
            File.Delete(ClosedFile);
        }
        catch (Exception ex)
        {
            Log.Write($"note not removed: {ex.Message}");
        }
    }

    public static bool WasClosed()
    {
        try
        {
            return File.Exists(ClosedFile) && SignIn() is var (at, _) && File.ReadAllText(ClosedFile) == $"{at}";
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Time of the sign-in and the current time.</summary>
    private static (long At, long Now)? SignIn()
    {
        const int LogonTime = 200, CurrentTime = 208;
        if (!WTSQuerySessionInformation(0, -1, 24 /* WTSSessionInfo */, out var info, out _)) return null;
        try
        {
            return (Marshal.ReadInt64(info, LogonTime), Marshal.ReadInt64(info, CurrentTime));
        }
        finally
        {
            WTSFreeMemory(info);
        }
    }

    /// <summary>Nothing to do: the start of the agent is the work.</summary>
    private sealed partial class SignInTask : IBackgroundTask
    {
        public void Run(IBackgroundTaskInstance taskInstance)
        {
        }
    }

    [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClassFactory
    {
        [PreserveSig] int CreateInstance(nint outer, in Guid iid, out nint instance);
        [PreserveSig] int LockServer(bool locked);
    }

    private sealed class Factory : IClassFactory
    {
        public int CreateInstance(nint outer, in Guid iid, out nint instance)
        {
            instance = 0;
            if (outer != 0) return unchecked((int)0x80040110); // CLASS_E_NOAGGREGATION
            var task = MarshalInspectable<object>.FromManaged(new SignInTask());
            try
            {
                return Marshal.QueryInterface(task, in iid, out instance);
            }
            finally
            {
                Marshal.Release(task);
            }
        }

        public int LockServer(bool locked) => 0;
    }

    [DllImport("ole32.dll")]
    private static extern int CoRegisterClassObject(in Guid clsid, [MarshalAs(UnmanagedType.IUnknown)] object factory, uint context, uint flags, out uint cookie);

    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW")]
    private static extern bool WTSQuerySessionInformation(nint server, int session, int infoClass, out nint buffer, out uint bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(nint memory);
}
