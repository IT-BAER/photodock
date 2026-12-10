using System.Globalization;
using Photodock.Core;

namespace Photodock.Agent;

/// <summary>Local log only (no telemetry): %LOCALAPPDATA%\Photodock\agent.log, trimmed at 1 MB.</summary>
internal static class Log
{
    private static readonly string Path = System.IO.Path.Combine(AppPaths.DataFolder, "agent.log");
    private static readonly Lock Sync = new();

    public static void Write(string message)
    {
        lock (Sync)
        {
            try
            {
                if (File.Exists(Path) && new FileInfo(Path).Length > 1_000_000) File.Delete(Path);
                File.AppendAllText(Path, $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} {message}{Environment.NewLine}");
            }
            catch (IOException)
            {
                // Logging must never stop the agent.
            }
        }
    }
}
