using System.Runtime.InteropServices;

namespace Photodock.Core;

/// <summary>Locations and names shared by the app and the agent.</summary>
public static partial class AppPaths
{
    /// <summary>Family name of the MSIX package, or null in an unpackaged development build.</summary>
    public static string? PackageFamily { get; } = ReadPackageFamily();

    /// <summary>
    /// App data (databases, logs). The package gets its own data folder, which Windows removes on uninstall.
    /// PHOTODOCK_DATA overrides both for development test runs.
    /// </summary>
    public static string DataFolder { get; } = Directory.CreateDirectory(
        Environment.GetEnvironmentVariable("PHOTODOCK_DATA") is { Length: > 0 } dev ? dev
            : PackageFamily is { } family ? Path.Combine(LocalAppData, "Packages", family, "LocalState")
            : Path.Combine(LocalAppData, "Photodock")).FullName;

    public static string RecordDatabase => Path.Combine(DataFolder, "photodock.db");

    /// <summary>Separate file, so indexing never locks the import record the agent reads.</summary>
    public static string CatalogDatabase => Path.Combine(DataFolder, "catalog.db");

    /// <summary>Held by the running app; the agent stays quiet while it exists.</summary>
    public const string AppMutex = @"Local\Photodock.App";

    /// <summary>Held by the running agent; one agent per user session.</summary>
    public const string AgentMutex = @"Local\Photodock.Agent";

    /// <summary>Set by the app when the user turns the agent off.</summary>
    public const string AgentStopEvent = @"Local\Photodock.Agent.Stop";

    public const string AppExe = "Photodock.exe";
    public const string AgentExe = "Photodock.Agent.exe";

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static unsafe string? ReadPackageFamily()
    {
        var length = 256u;
        var name = stackalloc char[(int)length];
        return GetCurrentPackageFamilyName(ref length, name) == 0 ? new string(name) : null;
    }

    [LibraryImport("kernel32.dll")]
    private static unsafe partial int GetCurrentPackageFamilyName(ref uint length, char* name);
}
