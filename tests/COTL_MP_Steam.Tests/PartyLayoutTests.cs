using COTL_MP_Steam.Core.Sync;
using Xunit;

namespace COTL_MP_Steam.Tests;

public sealed class PartyLayoutTests
{
    [Fact]
    public void HostUsesIdentityMapping()
    {
        var host = new PartyLayout(isClient: false, localSlot: 0, new[] { 1, 2, 3 });
        for (int slot = 0; slot < 4; slot++)
        {
            Assert.Equal(slot, host.LocalIndexFor(slot));
            Assert.Equal(slot, host.NetworkSlotFor(slot));
        }
    }

    [Fact]
    public void GuestInSlotOneOwnsLocalGoatIndexOne()
    {
        var guest = new PartyLayout(isClient: true, localSlot: 1, new[] { 1, 2, 3 });
        Assert.Equal(0, guest.LocalIndexFor(0)); // host lamb puppet
        Assert.Equal(1, guest.LocalIndexFor(1)); // own goat
        Assert.Equal(2, guest.LocalIndexFor(2)); // other guest
        Assert.Equal(3, guest.LocalIndexFor(3));
        Assert.Equal(1, guest.NetworkSlotFor(1));
        Assert.Equal(2, guest.NetworkSlotFor(2));
    }

    [Fact]
    public void GuestInSlotThreeStillOwnsLocalIndexOneAndOthersShiftUp()
    {
        var guest = new PartyLayout(isClient: true, localSlot: 3, new[] { 1, 2, 3 });
        Assert.Equal(0, guest.LocalIndexFor(0));
        Assert.Equal(1, guest.LocalIndexFor(3)); // own goat is always local index 1
        Assert.Equal(2, guest.LocalIndexFor(1)); // other guests in ascending net slot order
        Assert.Equal(3, guest.LocalIndexFor(2));
        Assert.Equal(3, guest.NetworkSlotFor(1));
        Assert.Equal(1, guest.NetworkSlotFor(2));
        Assert.Equal(2, guest.NetworkSlotFor(3));
    }

    [Fact]
    public void MissingSlotsMapToMinusOne()
    {
        var host = new PartyLayout(isClient: false, localSlot: 0);
        Assert.Equal(-1, host.LocalIndexFor(-1));
        Assert.Equal(-1, host.LocalIndexFor(4));
        Assert.Equal(-1, host.NetworkSlotFor(4));

        var guest = new PartyLayout(isClient: true, localSlot: 2, new[] { 1, 2 });
        Assert.Equal(2, guest.NetworkSlotFor(1));
        Assert.Equal(-1, guest.LocalIndexFor(3)); // no third guest in the party
    }

    [Fact]
    public void RebuildFollowsRosterChanges()
    {
        var guest = new PartyLayout(isClient: true, localSlot: 1, new[] { 1, 2 });
        Assert.Equal(2, guest.LocalIndexFor(2));
        Assert.Equal(-1, guest.LocalIndexFor(3));
        guest.Rebuild(new[] { 3, 2, 1 });
        Assert.Equal(2, guest.LocalIndexFor(2));
        Assert.Equal(3, guest.LocalIndexFor(3));
        guest.Rebuild(new[] { 1 });
        Assert.Equal(-1, guest.LocalIndexFor(2));
    }

    [Fact]
    public void DuplicateAndInvalidSlotsAreIgnored()
    {
        var guest = new PartyLayout(isClient: true, localSlot: 1, new[] { 1, 1, 0, 5, -2, 2, 2 });
        Assert.Equal(2, guest.LocalIndexFor(2));
        Assert.Equal(-1, guest.LocalIndexFor(5));
        Assert.Equal(1, guest.LocalIndexFor(1)); // own slot never remapped
    }
}
