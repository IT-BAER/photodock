using System.Collections.Concurrent;

namespace Photodock.Core.Agent;

/// <summary>Tracks which phones the agent has already handled during their current connection. Phones are named by their Windows device id, in any case.</summary>
public sealed class PhoneSightings
{
    // Arrivals and removals of each phone so far.
    private readonly ConcurrentDictionary<string, long> _changes = new(StringComparer.OrdinalIgnoreCase);

    // The changes that each handled phone had before its scan.
    private readonly Dictionary<string, long> _handled = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _shown = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, long> _settled = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A phone arrived or left. May come from any thread.</summary>
    public void NoteChange(string id) => _changes.AddOrUpdate(id, 1, (_, n) => n + 1);

    /// <summary>Waits until no phone has arrived or left for <paramref name="quiet"/>: a phone that just came back lists only a part of its photos.</summary>
    /// <param name="limit">Longest wait, so that a phone with a loose cable does not hold back the others.</param>
    public async Task SettleAsync(TimeSpan quiet, TimeSpan limit)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long before;
        do
        {
            before = _changes.Values.Sum();
            await Task.Delay(quiet);
            _settled = new(_changes, StringComparer.OrdinalIgnoreCase);
        }
        while (_settled.Values.Sum() != before && clock.Elapsed < limit);
    }

    /// <summary>
    /// Phones in <paramref name="connectedNow"/> not handled yet, or connected again since their last scan began: that scan may have listed only a part.
    /// Phones that left are forgotten, so a reconnect counts again.
    /// </summary>
    public IReadOnlyList<string> Update(IEnumerable<string> connectedNow)
    {
        var connected = connectedNow.ToList();
        foreach (var gone in _handled.Keys.Union(_shown.Keys, StringComparer.OrdinalIgnoreCase).Except(connected, StringComparer.OrdinalIgnoreCase).ToList())
        {
            _handled.Remove(gone);
            _shown.Remove(gone);
        }
        var due = connected.Where(id => !_handled.TryGetValue(id, out var changes) || changes != _changes.GetValueOrDefault(id)).ToList();
        foreach (var id in due) _handled[id] = _settled.GetValueOrDefault(id);
        return due;
    }

    /// <summary>False when the phone arrived or left since its scan began; it then counts again on the next update.</summary>
    /// <param name="quiet">Time to wait first: Windows often reports the removal later than the scan ends.</param>
    public async Task<bool> StayedAsync(string id, TimeSpan quiet)
    {
        bool Stayed() => _handled.GetValueOrDefault(id) == _changes.GetValueOrDefault(id);
        if (Stayed()) await Task.Delay(quiet);
        return Stayed();
    }

    /// <summary>True when there are more new photos than at the last <see cref="NoteCount"/> during this connection.</summary>
    public bool IsNews(string id, int count) => count > _shown.GetValueOrDefault(id);

    /// <summary>Notes the new photos of a complete scan, after the user was told about them.</summary>
    public void NoteCount(string id, int count) => _shown[id] = count;

    /// <summary>Makes the phone count again on the next update, for example after a scan that could not read it.</summary>
    public void Forget(string id) => _handled.Remove(id);
}
