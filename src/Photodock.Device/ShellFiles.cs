using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Storage;

namespace Photodock.Device;

/// <summary>What the info panel shows beyond the catalog data; null where the file has none.</summary>
public sealed record PhotoDetails(
    string? Camera, uint? Width, uint? Height, double? FNumber, double? ExposureSeconds, int? Iso, double? FocalLength,
    TimeSpan? Duration, double? Latitude, double? Longitude);

/// <summary>File actions that belong to Windows: recycle bin, Explorer, wallpaper, file properties.</summary>
public static class ShellFiles
{
    /// <summary>
    /// Moves the files to the recycle bin and returns the ones that are gone. Where a drive has no recycle bin,
    /// Windows asks the user before it deletes for good. Errors are shown by Windows.
    /// </summary>
    public static Task<IReadOnlyList<string>> RecycleAsync(IReadOnlyList<string> paths, nint owner)
    {
        var done = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var op = new FileOperation
                {
                    Owner = owner,
                    Function = FO_DELETE,
                    From = string.Join('\0', paths) + "\0\0",
                    // Not FOF_NOCONFIRMATION: with it a network drive deletes for good without the warning.
                    Flags = FOF_ALLOWUNDO | FOF_WANTNUKEWARNING,
                };
                _ = SHFileOperationW(ref op);
                done.SetResult(paths.Where(p => !File.Exists(p)).ToList());
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        });
        // The shell shows its dialogs on this thread and needs a single-threaded apartment for them.
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return done.Task;
    }

    /// <summary>True when the user or a policy has switched on the delete confirmation of Windows, so <see cref="RecycleAsync"/> asks by itself.</summary>
    public static bool WindowsAsksBeforeDelete()
    {
        var state = NoConfirmRecycle;
        SHGetSettings(ref state, SSF_NOCONFIRMRECYCLE);
        return (state & NoConfirmRecycle) == 0;
    }

    public static void ShowInExplorer(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false })?.Dispose();

    /// <summary>Sets the picture on every monitor; Windows keeps the user's fit setting.</summary>
    public static void SetWallpaper(string path)
    {
        var desktop = (IDesktopWallpaper)new DesktopWallpaper();
        try
        {
            desktop.SetWallpaper(null, path);
        }
        finally
        {
            Marshal.ReleaseComObject(desktop);
        }
    }

    /// <remarks>Off the UI thread for the same reason as <see cref="ShellThumbnails.GetAsync"/>.</remarks>
    public static Task<PhotoDetails> ReadDetailsAsync(string path) => Task.Run(async () =>
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        var p = await file.Properties.RetrievePropertiesAsync(
        [
            "System.Photo.CameraModel", "System.Photo.CameraManufacturer",
            "System.Image.HorizontalSize", "System.Image.VerticalSize", "System.Video.FrameWidth", "System.Video.FrameHeight",
            "System.Photo.FNumber", "System.Photo.ExposureTime", "System.Photo.ISOSpeed", "System.Photo.FocalLength", "System.Media.Duration",
        ]);
        T? Get<T>(string key) where T : struct => p.TryGetValue(key, out var v) && v is T t ? t : null;
        string? Text(string key) => p.TryGetValue(key, out var v) && v is string s && s.Trim() is { Length: > 0 } t ? t : null;

        var maker = Text("System.Photo.CameraManufacturer");
        var model = Text("System.Photo.CameraModel");
        // Some makers repeat their name in the model ("Canon", "Canon EOS R6").
        var camera = maker is null || model is null || model.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? model ?? maker : $"{maker} {model}";
        var image = await file.Properties.GetImagePropertiesAsync();
        return new PhotoDetails(camera,
            Get<uint>("System.Image.HorizontalSize") ?? Get<uint>("System.Video.FrameWidth"),
            Get<uint>("System.Image.VerticalSize") ?? Get<uint>("System.Video.FrameHeight"),
            Get<double>("System.Photo.FNumber"), Get<double>("System.Photo.ExposureTime"), Get<ushort>("System.Photo.ISOSpeed"),
            Get<double>("System.Photo.FocalLength"),
            Get<ulong>("System.Media.Duration") is { } ticks ? TimeSpan.FromTicks((long)ticks) : null,
            image.Latitude, image.Longitude);
    });

    /// <summary>Third bit of SHELLFLAGSTATE.</summary>
    private const uint NoConfirmRecycle = 4;
    private const uint SSF_NOCONFIRMRECYCLE = 0x8000;
    private const uint FO_DELETE = 3;
    private const ushort FOF_ALLOWUNDO = 0x40, FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public nint Owner;
        public uint Function;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public nint NameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? ProgressTitle;
    }

    [DllImport("shell32.dll")]
    private static extern void SHGetSettings(ref uint state, uint mask);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref FileOperation operation);

    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaper;

    // Only the first method is declared; the interface has more after it.
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
    }
}
