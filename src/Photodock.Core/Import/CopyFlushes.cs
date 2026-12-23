using System.Collections.Concurrent;

namespace Photodock.Core.Import;

/// <summary>Which copies of one import are complete and on the disk itself, so that a power loss cannot damage them. Each file is flushed once.</summary>
/// <remarks>Only for copies that already have their listed size.</remarks>
/// <param name="acceptCut">The user wants copies without their end too. Their originals still stay.</param>
public sealed class CopyFlushes(bool acceptCut = false)
{
    // False: the copy counts, but its original must stay. Its place does not allow a flush, or the picture has no end.
    private readonly ConcurrentDictionary<string, bool> _copies = new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, bool> _cut = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Copies that Windows ended too early, see <see cref="ConvertedCopy"/>.</summary>
    public IEnumerable<string> Cut => _cut.Keys;

    public IEnumerable<string> Flushed => _copies.Where(c => c.Value).Select(c => c.Key);

    /// <summary>True when the copy is on the disk itself. Only then may its original be deleted.</summary>
    /// <param name="attempts">Tries, 200 ms apart, while another program has the file open.</param>
    public bool Flush(string path, int attempts)
    {
        if (_copies.TryGetValue(path, out var flushed) && flushed) return true;
        if (_cut.ContainsKey(path)) return false;
        try
        {
            if (!acceptCut && ConvertedCopy.CompleteLength(path, path, (ulong)new FileInfo(path).Length, attempts) is null)
            {
                _cut[path] = true;
                return false;
            }
            ImportVerifier.FlushToDisk(path, attempts);
            return _copies[path] = !ConvertedCopy.IsIncomplete(path, attempts);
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
