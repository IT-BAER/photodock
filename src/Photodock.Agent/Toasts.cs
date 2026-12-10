using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Photodock.Core;
using Photodock.Core.Import;
using Photodock.Device;

namespace Photodock.Agent;

internal static class Toasts
{
    private const string LaunchKey = "launch";

    /// <summary>"Galaxy A56: 6 neue Fotos"; a click opens Photodock on that phone's import gallery.</summary>
    public static void ShowNewPhotos(Phone phone, int count)
    {
        var launch = ImportLaunch.Argument(phone.Id);
        var notification = new AppNotificationBuilder()
            .AddArgument(LaunchKey, launch)
            .AddText(Strings.Format("ToastTitle", phone.DisplayName, count))
            .AddText(Strings.Get("ToastBody"))
            .AddButton(new AppNotificationButton(Strings.Get("ToastImport")).AddArgument(LaunchKey, launch))
            .BuildNotification();
        // One toast per phone: a newer count replaces the older toast.
        notification.Tag = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(phone.Id)))[..16];
        notification.Group = "new-photos";
        AppNotificationManager.Default.Show(notification);
        Log.Write($"toast: {phone.DisplayName}, {count} new");
    }

    public static void OnInvoked(IDictionary<string, string> arguments)
    {
        if (arguments.TryGetValue(LaunchKey, out var launch)) LaunchApp(launch);
    }

    public static void LaunchApp(string arguments = "")
    {
        var exe = Path.Combine(AppContext.BaseDirectory, AppPaths.AppExe);
        try
        {
            Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Log.Write($"launch failed: {exe}: {ex.Message}");
        }
    }
}
