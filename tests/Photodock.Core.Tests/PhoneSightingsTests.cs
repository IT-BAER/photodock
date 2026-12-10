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
}
