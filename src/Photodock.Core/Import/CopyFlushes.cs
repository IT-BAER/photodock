using System.Collections.Concurrent;

namespace Photodock.Core.Import;

/// <summary>Which copies of one import are on the disk itself, so that a power loss cannot damage them. Each file is flushed once.</summary>
public sealed class CopyFlushes
{
    // False: the place of this copy does not allow a flush.
    private readonly ConcurrentDictionary<string, bool> _copies = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string> Flushed => _copies.Where(c => c.Value).Select(c => c.Key);

    /// <summary>True when the copy is on the disk itself. Only then may its original be deleted.</summary>
    /// <param name="attempts">Tries, 200 ms apart, while another program has the file open.</param>
    public bool Flush(string path, int attempts)
    {
        if (_copies.TryGetValue(path, out var flushed) && flushed) return true;
        try
        {
            ImportVerifier.FlushToDisk(path, attempts);
            return _copies[path] = true;
        }
        catch (Exception e)
        {
            if (ImportVerifier.CannotFlush(e)) _copies[path] = false;
            else _copies.TryRemove(path, out _);
            return false;
        }
    }

    /// <summary>True when the copy counts as imported. A blocked or failed flush does not: the copy may be lost with its drive.</summary>
    public bool Counts(string path, int attempts) => Flush(path, attempts) || _copies.ContainsKey(path);
}
