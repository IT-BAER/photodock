using System.Runtime.InteropServices;

namespace Photodock.Device;

/// <summary>The volume that holds a folder: a drive letter, a network share, or a drive that is mounted in a folder.</summary>
internal sealed class TargetVolume
{
    private const int AccessDenied = 5;

    private readonly string? _root;

    public TargetVolume(string folder)
    {
        var buffer = new char[folder.Length + 2];
        _root = Quietly(() => GetVolumePathName(folder, buffer, (uint)buffer.Length)) ? new string(buffer, 0, Array.IndexOf(buffer, '\0'))
            : Path.GetPathRoot(folder) is { Length: > 0 } root ? Path.TrimEndingDirectorySeparator(root) + '\\' : null;
    }

    /// <summary>The root of a network share can be closed to the user although the folder works; that is not a lost volume.</summary>
    public bool IsGone => _root is not null && Quietly(() => !GetVolumeInformation(_root, 0, 0, 0, 0, 0, 0, 0) && Marshal.GetLastWin32Error() != AccessDenied);

    /// <summary>Without this mode Windows asks for a disk in a dialog and waits when a card reader is empty.</summary>
    private static bool Quietly(Func<bool> call)
    {
        const uint FailCriticalErrors = 1;
        SetThreadErrorMode(FailCriticalErrors, out var before);
        try
        {
            return call();
        }
        finally
        {
            SetThreadErrorMode(before, out _);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern bool SetThreadErrorMode(uint mode, out uint before);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathName(string path, [Out] char[] root, uint length);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformation(string root, nint name, uint nameLength, nint serial, nint component, nint flags, nint fileSystem, uint fileSystemLength);
}
