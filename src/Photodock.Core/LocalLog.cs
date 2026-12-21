using System.Globalization;

namespace Photodock.Core;

/// <summary>A log file on this PC only (no telemetry). At <paramref name="limit"/> bytes the file moves to ".old" and a new one starts.</summary>
public sealed class LocalLog(string path, long limit = 1_000_000)
{
    private readonly Lock _sync = new();

    public void Write(string message)
    {
        lock (_sync)
        {
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length > limit) File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} {message}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Logging must never stop the program.
            }
        }
    }
}
