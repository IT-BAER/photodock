using Photodock.Core.Agent;

namespace Photodock.Core.Tests;

public sealed class PhoneSightingsTests
{
    [Fact]
    public void A_phone_is_reported_once_per_connection()
    {
        var sightings = new PhoneSightings();

        Assert.Equal(["A", "B"], sightings.Update(["A", "B"]));
        Assert.Empty(sightings.Update(["A", "B"]));
        Assert.Empty(sightings.Update(["B"]));
        Assert.Equal(["A"], sightings.Update(["A", "B"]));
    }

    [Fact]
    public void A_forgotten_phone_is_reported_again_while_still_connected()
    {
        var sightings = new PhoneSightings();
        sightings.Update(["A"]);

        sightings.Forget("A");

        Assert.Equal(["A"], sightings.Update(["A"]));
    }

    [Fact]
    public async Task The_wait_for_a_new_phone_starts_again_with_every_change()
    {
        var sightings = new PhoneSightings();
        sightings.NoteChange(); // removed
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var settled = sightings.SettleAsync(TimeSpan.FromMilliseconds(400));
        await Task.Delay(200, TestContext.Current.CancellationToken);
        sightings.NoteChange(); // back again

        Assert.Equal(2, await settled);
        Assert.True(clock.ElapsedMilliseconds >= 580, $"{clock.ElapsedMilliseconds} ms");
    }

    /// <summary>The watcher reports each arrival and removal; a quick reconnect lies between two updates and is not visible in the list.
    /// The removal is often reported only after the scan has ended with the photos read so far.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_phone_reconnected_during_its_scan_is_scanned_again(bool reportedLate)
    {
        var quiet = TimeSpan.FromMilliseconds(300);
        var sightings = new PhoneSightings();
        sightings.Update(["A"]);
        var scan = sightings.Changes;

        Assert.False(await sightings.ForgetIfChangedAsync(scan, "A", quiet));
        Assert.Empty(sightings.Update(["A"]));

        if (!reportedLate) sightings.NoteChange();
        var changed = sightings.ForgetIfChangedAsync(scan, "A", quiet);
        if (reportedLate) sightings.NoteChange();

        Assert.True(await changed);
        Assert.Equal(["A"], sightings.Update(["A"]));
    }
}
