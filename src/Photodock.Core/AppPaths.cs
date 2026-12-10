namespace Photodock.Core;

/// <summary>Locations and names shared by the app and the agent.</summary>
public static class AppPaths
{
    /// <summary>App data (record DB, agent log). PHOTODOCK_DATA overrides it for development test runs.</summary>
    public static string DataFolder { get; } = Directory.CreateDirectory(
        Environment.GetEnvironmentVariable("PHOTODOCK_DATA") is { Length: > 0 } dev
            ? dev
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Photodock")).FullName;

    public static string RecordDatabase => Path.Combine(DataFolder, "photodock.db");

    /// <summary>Separate file, so indexing never locks the import record the agent reads.</summary>
    public static string CatalogDatabase => Path.Combine(DataFolder, "catalog.db");

    /// <summary>Held by the running app; the agent stays quiet while it exists.</summary>
    public const string AppMutex = @"Local\Photodock.App";

    /// <summary>Held by the running agent; one agent per user session.</summary>
    public const string AgentMutex = @"Local\Photodock.Agent";

    public const string AppExe = "Photodock.exe";
    public const string AgentExe = "Photodock.Agent.exe";
}
