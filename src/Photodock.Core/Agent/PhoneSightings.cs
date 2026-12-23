namespace Photodock.Core.Agent;

/// <summary>Tracks which phones the agent has already handled during their current connection.</summary>
public sealed class PhoneSightings
{
    private readonly HashSet<string> _handled = [];
    private long _changes;

    /// <summary>Counts arrivals and removals of phones.</summary>
    public long Changes => Interlocked.Read(ref _changes);

    /// <summary>A phone arrived or left. May come from any thread.</summary>
    public void NoteChange() => Interlocked.Increment(ref _changes);

    /// <summary>Waits until no phone has arrived or left for <paramref name="quiet"/>: a phone that just came back lists only a part of its photos.</summary>
    /// <returns><see cref="Changes"/> at that time.</returns>
    public async Task<long> SettleAsync(TimeSpan quiet)
    {
        while (true)
        {
            var before = Changes;
            await Task.Delay(quiet);
            if (Changes == before) return before;
        }
    }

    /// <summary>A phone that was reconnected during its scan listed only a part of its photos, but <see cref="Update"/> does not notice a quick reconnect.</summary>
    /// <param name="since"><see cref="Changes"/> before the scan.</param>
    /// <param name="quiet">Time to wait first: Windows reports the removal later than the scan ends.</param>
    /// <returns>True when a phone arrived or left since then; <paramref name="phoneId"/> then counts again on the next update.</returns>
    public async Task<bool> ForgetIfChangedAsync(long since, string phoneId, TimeSpan quiet)
    {
        if (Changes == since) await Task.Delay(quiet);
        if (Changes == since) return false;
        Forget(phoneId);
        return true;
    }

    /// <summary>Phones in <paramref name="connectedNow"/> not handled yet. Phones that left are forgotten, so a reconnect counts again.</summary>
    public IReadOnlyList<string> Update(IEnumerable<string> connectedNow)
    {
        var connected = connectedNow.ToList();
        _handled.IntersectWith(connected);
        return connected.Where(_handled.Add).ToList();
    }

    /// <summary>Makes <paramref name="phoneId"/> count again on the next update, for example after a scan that could not read it.</summary>
    public void Forget(string phoneId) => _handled.Remove(phoneId);
}
