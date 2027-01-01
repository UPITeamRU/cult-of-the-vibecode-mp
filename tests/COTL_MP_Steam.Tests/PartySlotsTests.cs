using COTL_MP_Steam.Core.Sync;
using Xunit;

namespace COTL_MP_Steam.Tests;

public sealed class PartySlotsTests
{
    private const ulong Host = 100;
    private const ulong A = 201;
    private const ulong B = 202;
    private const ulong C = 203;
    private const ulong D = 204;

    [Fact]
    public void FourPlayerPartyAssignsSlotsOneToThree()
    {
        var party = new PartySlots(3);
        Assert.Equal(4, party.MaxPlayers);
        Assert.Equal(1, party.Assign(A));
        Assert.Equal(2, party.Assign(B));
        Assert.Equal(3, party.Assign(C));
        Assert.True(party.IsFull);
        Assert.Equal(0, party.Assign(D)); // full: host slot means "rejected"
        Assert.Equal(3, party.GuestCount);
    }

    [Fact]
    public void TwoPlayerPartyRefusesTheThirdGuest()
    {
        var party = new PartySlots(1);
        Assert.Equal(2, party.MaxPlayers);
        Assert.Equal(1, party.Assign(A));
        Assert.True(party.IsFull);
        Assert.Equal(0, party.Assign(B));
        Assert.Equal(1, party.GuestCount);
    }

    [Fact]
    public void RejoiningGuestKeepsItsSlot()
    {
        var party = new PartySlots(3);
        party.Assign(A);
        Assert.Equal(2, party.Assign(B));
        Assert.Equal(2, party.Assign(B));
        Assert.Equal(2, party.GuestCount);
    }

    [Fact]
    public void FreedSlotIsReusedByTheNextGuest()
    {
        var party = new PartySlots(3);
        party.Assign(A);
        party.Assign(B);
        party.Assign(C);
        Assert.True(party.Release(B));
        Assert.False(party.Release(B));
        Assert.Equal(2, party.Assign(D));
        Assert.True(party.IsFull);
    }

    [Fact]
    public void HostMapsToSlotZero()
    {
        var party = new PartySlots(3);
        party.Assign(A);
        Assert.Equal(0, party.SlotFor(Host, Host));
        Assert.Equal(1, party.SlotFor(A, Host));
        Assert.Equal(0, party.SlotFor(999, Host)); // unknown id is never a guest
        Assert.False(party.TryGetSlot(999, out _));
        Assert.True(party.TryGetGuest(1, out ulong guest));
        Assert.Equal(A, guest);
    }

    [Fact]
    public void LimitsAreClampedToSupportedPartySize()
    {
        Assert.Equal(3, new PartySlots(10).MaxGuests);
        Assert.Equal(1, new PartySlots(0).MaxGuests);
        Assert.True(PartySlots.IsGuestSlot(3));
        Assert.False(PartySlots.IsGuestSlot(4));
        Assert.False(PartySlots.IsGuestSlot(0));
    }

    [Fact]
    public void ClearFreesEveryone()
    {
        var party = new PartySlots(3);
        party.Assign(A);
        party.Assign(B);
        party.Clear();
        Assert.Equal(0, party.GuestCount);
        Assert.Equal(1, party.Assign(C));
    }
}
