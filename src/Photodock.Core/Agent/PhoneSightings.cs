namespace Photodock.Core.Agent;

/// <summary>Tracks which phones the agent has already handled during their current connection.</summary>
public sealed class PhoneSightings
{
    private readonly HashSet<string> _handled = [];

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
