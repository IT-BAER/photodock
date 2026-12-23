using Photodock.Core.Agent;

namespace Photodock.Core.Tests;

public sealed class PhoneSightingsTests
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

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
        sightings.NoteChange("A"); // removed
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var settled = sightings.SettleAsync(TimeSpan.FromMilliseconds(400), Limit);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        sightings.NoteChange("A"); // back again
        await settled;

        Assert.True(clock.ElapsedMilliseconds >= 580, $"{clock.ElapsedMilliseconds} ms");
        Assert.Equal(["A"], sightings.Update(["A"]));
        Assert.Empty(sightings.Update(["A"]));
    }

    /// <summary>The watcher reports each arrival and removal; a quick reconnect lies between two updates and is not visible in the list.
    /// The removal is often reported only after the scan has ended with the photos read so far.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_phone_reconnected_during_its_scan_is_scanned_again(bool reportedLate)
    {
        var sightings = new PhoneSightings();
        sightings.Update(["A"]);

        Assert.True(await sightings.StayedAsync("A", Quiet));
        Assert.Empty(sightings.Update(["A"]));

        if (!reportedLate) sightings.NoteChange("a"); // Windows writes the id in different cases
        var stayed = sightings.StayedAsync("A", Quiet);
        if (reportedLate) sightings.NoteChange("a");

        Assert.False(await stayed);
        Assert.Equal(["A"], sightings.Update(["A"]));
    }

    /// <summary>However late Windows reports the reconnect, the phone is scanned again, and a higher number replaces the wrong one.</summary>
    [Fact]
    public async Task A_number_from_an_interrupted_scan_is_corrected()
    {
        var sightings = new PhoneSightings();
        sightings.Update(["A"]);
        Assert.True(await sightings.StayedAsync("A", Quiet));
        Assert.True(sightings.IsNews("A", 5));
        // Not shown, for example because the notification failed.
        Assert.True(sightings.IsNews("A", 5));
        sightings.NoteCount("A", 5);
        Assert.False(sightings.IsNews("A", 5));

        sightings.NoteChange("A");
        sightings.NoteChange("A");
        await sightings.SettleAsync(Quiet, Limit);

        Assert.Equal(["A"], sightings.Update(["A"]));
        Assert.True(sightings.IsNews("A", 12));
        sightings.NoteCount("A", 12);
        Assert.Empty(sightings.Update(["A"]));
        // The same photos are not announced twice, except after a new connection.
        Assert.False(sightings.IsNews("A", 12));
        sightings.Update([]);
        sightings.Update(["A"]);
        Assert.True(sightings.IsNews("A", 12));
        // All imported, then 5 new ones.
        sightings.NoteCount("A", 0);
        Assert.True(sightings.IsNews("A", 5));
    }

    /// <summary>A change right after the wait means that the scan may see only a part.</summary>
    [Fact]
    public async Task A_change_between_the_wait_and_the_scan_counts()
    {
        var sightings = new PhoneSightings();
        sightings.NoteChange("A");
        await sightings.SettleAsync(Quiet, Limit);
        sightings.NoteChange("A");

        Assert.Equal(["A"], sightings.Update(["A"]));
        Assert.False(await sightings.StayedAsync("A", Quiet));
    }

    [Fact]
    public async Task A_phone_with_a_loose_cable_does_not_hold_back_the_others()
    {
        var sightings = new PhoneSightings();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var loose = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                sightings.NoteChange("loose");
                await Task.Delay(50, CancellationToken.None);
            }
        }, stop.Token);

        await sightings.SettleAsync(Quiet, TimeSpan.FromSeconds(1)).WaitAsync(TimeSpan.FromSeconds(10), stop.Token);

        Assert.Equal(["A", "loose"], sightings.Update(["A", "loose"]));
        Assert.True(await sightings.StayedAsync("A", Quiet));
        Assert.False(await sightings.StayedAsync("loose", Quiet));
        stop.Cancel();
        await loose;
    }
}
