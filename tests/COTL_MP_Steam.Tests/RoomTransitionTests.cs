using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Tests.Harness;
using Xunit;

namespace COTL_MP_Steam.Tests;

[Collection(SyncMutantsCollection.Name)]
public sealed class RoomTransitionTests
{
    internal static void AssertEliminatesRoomPingPong()
    {
        var guest = new RoomTransitionStateMachine();
        guest.Reset(new RoomCoord(0, 1), initialEpoch: 1);

        // Host enters (0,2) at epoch 2 -> Guest starts fade.
        var cmd2 = new RoomChangeCommand(2, new RoomCoord(0, 2), EntryDirection.South, new NetVec3(0f, -3f, 0f), new NetVec3(0.8f, -2.5f, 0f));
        Assert.True(guest.OnHostRoomChange(cmd2, now: 1.0, out var exec1));
        Assert.Equal(2u, exec1.Epoch);
        Assert.Equal(RoomTransitionPhase.Transitioning, guest.Phase);

        // While Guest is mid-fade, host rapidly bounces (0,2) -> (0,1) -> (0,2) -> (0,1).
        var cmd3 = new RoomChangeCommand(3, new RoomCoord(0, 1), EntryDirection.North, new NetVec3(0f, 3f, 0f), new NetVec3(0.8f, 2.5f, 0f));
        var cmd4 = new RoomChangeCommand(4, new RoomCoord(0, 2), EntryDirection.South, new NetVec3(0f, -3f, 0f), new NetVec3(0.8f, -2.5f, 0f));
        var cmd5 = new RoomChangeCommand(5, new RoomCoord(0, 1), EntryDirection.North, new NetVec3(0f, 3f, 0f), new NetVec3(0.8f, 2.5f, 0f));

        Assert.False(guest.OnHostRoomChange(cmd3, now: 1.1, out _));
        Assert.False(guest.OnHostRoomChange(cmd4, now: 1.2, out _));
        Assert.False(guest.OnHostRoomChange(cmd5, now: 1.3, out _));
        Assert.Equal(3, guest.CoalescedTransitionCount);

        // Guest finishes initial fade to (0,2) -> executes ONLY coalesced latest epoch 5 to (0,1).
        Assert.True(guest.CompleteGuestRoomPlacement(2, new RoomCoord(0, 2), now: 1.5, out var next));
        Assert.True(next.HasValue);
        Assert.Equal(5u, next!.Value.Epoch);
        Assert.Equal(new RoomCoord(0, 1), next.Value.Target);

        // Guest completes epoch 5 placement -> Idle in (0,1), total applied = 2 (instead of 4 ping-pong fades!).
        Assert.False(guest.CompleteGuestRoomPlacement(5, new RoomCoord(0, 1), now: 2.0, out var none));
        Assert.Null(none);
        Assert.Equal(RoomTransitionPhase.Idle, guest.Phase);
        Assert.Equal(new RoomCoord(0, 1), guest.CurrentRoom);
        Assert.Equal(5u, guest.CurrentEpoch);
        Assert.Equal(2, guest.AppliedTransitionCount);
    }

    internal static void AssertIgnoresDuplicateOrStaleRoomChange()
    {
        var guest = new RoomTransitionStateMachine();
        guest.Reset(new RoomCoord(0, 0), initialEpoch: 4);

        var stale = new RoomChangeCommand(3, new RoomCoord(0, 1), EntryDirection.South, NetVec3.Zero, NetVec3.Zero);
        var dup = new RoomChangeCommand(4, new RoomCoord(0, 1), EntryDirection.South, NetVec3.Zero, NetVec3.Zero);

        Assert.False(guest.OnHostRoomChange(stale, now: 5.0, out _));
        Assert.False(guest.OnHostRoomChange(dup, now: 5.1, out _));
        Assert.Equal(2, guest.DroppedStaleCount);
        Assert.Equal(new RoomCoord(0, 0), guest.CurrentRoom);
        Assert.Equal(4u, guest.CurrentEpoch);
    }

    internal static void AssertSuppressesSnapshotApplicationDuringTransition()
    {
        var guest = new RoomTransitionStateMachine();
        guest.Reset(new RoomCoord(0, 0), initialEpoch: 3);

        var cmd4 = new RoomChangeCommand(4, new RoomCoord(1, 0), EntryDirection.West, new NetVec3(-4f, 0f, 0f), new NetVec3(-3.2f, 0.4f, 0f));
        Assert.True(guest.OnHostRoomChange(cmd4, now: 2.0, out _));

        // During transition(epoch=4): epoch 3 snapshots are neither accepted nor buffered;
        // epoch 4 snapshots are buffered (not applied prematurely).
        Assert.False(guest.ShouldAcceptSnapshot(3));
        Assert.False(guest.ShouldBufferSnapshot(3));
        Assert.False(guest.ShouldAcceptSnapshot(4));
        Assert.True(guest.ShouldBufferSnapshot(4));

        // Once placed in epoch 4: epoch 4 accepted, epoch 3 still rejected.
        guest.CompleteGuestRoomPlacement(4, new RoomCoord(1, 0), now: 2.5, out _);
        Assert.False(guest.ShouldAcceptSnapshot(3));
        Assert.True(guest.ShouldAcceptSnapshot(4));
    }

    internal static void AssertChurchDoorFallbackResolution()
    {
        const int ChurchDest = 10;
        const int DoorRoomDest = 11;
        var hostChurchPos = new NetVec3(3.00f, -6.15f, -0.29f);

        // Tier 1: exact match within 6u
        var nearCandidates = new[]
        {
            new DoorCandidate(DoorRoomDest, new NetVec3(3.1f, -6.0f, 0f), active: true, index: 0),
            new DoorCandidate(ChurchDest, new NetVec3(4.5f, -5.5f, 0f), active: true, index: 1),
        };
        var res1 = RoomTransitionStateMachine.ResolveBaseDoor(ChurchDest, hostChurchPos, nearCandidates);
        Assert.Equal(DoorMatchMode.ExactRadius, res1.Mode);
        Assert.Equal(1, res1.MatchedIndex);

        // Tier 2: Church door moved > 6u away -> destination fallback finds active Church door
        var farCandidates = new[]
        {
            new DoorCandidate(DoorRoomDest, new NetVec3(3.0f, -6.1f, 0f), active: true, index: 0),
            new DoorCandidate(ChurchDest, new NetVec3(18.0f, -15.0f, 0f), active: true, index: 2),
        };
        var res2 = RoomTransitionStateMachine.ResolveBaseDoor(ChurchDest, hostChurchPos, farCandidates);
        Assert.True(res2.Found);
        Assert.Equal(DoorMatchMode.DestinationFallback, res2.Mode);
        Assert.Equal(2, res2.MatchedIndex);

        // Tier 3: Newly built Temple not yet instantiated on Guest -> BiomeBaseManager direct fallback
        var noChurchCandidates = new[]
        {
            new DoorCandidate(DoorRoomDest, new NetVec3(3.0f, -6.1f, 0f), active: true, index: 0),
        };
        var res3 = RoomTransitionStateMachine.ResolveBaseDoor(ChurchDest, hostChurchPos, noChurchCandidates, allowManagerFallback: true);
        Assert.True(res3.Found);
        Assert.Equal(DoorMatchMode.BiomeBaseManagerFallback, res3.Mode);
    }

    internal static void AssertGuestDoorRequestDebounceAndSafety()
    {
        var host = new RoomTransitionStateMachine();
        host.Reset(new RoomCoord(0, 0), initialEpoch: 1);

        // Blocked while combat-locked or transitioning
        Assert.False(host.CanAcceptGuestDoorRequest(now: 1.0, combatLocked: true, transitionActive: false));
        Assert.False(host.CanAcceptGuestDoorRequest(now: 1.0, combatLocked: false, transitionActive: true));

        // Accepted when unlocked & idle
        Assert.True(host.CanAcceptGuestDoorRequest(now: 2.0, combatLocked: false, transitionActive: false));
        // Debounced within 1.0s
        Assert.False(host.CanAcceptGuestDoorRequest(now: 2.5, combatLocked: false, transitionActive: false));

        // Host executes room change -> activates 0.85s post-entry door immunity
        var cmd = host.BeginHostRoomChange(new RoomCoord(0, 1), EntryDirection.South, NetVec3.Zero, NetVec3.Zero, now: 3.1);
        Assert.NotNull(cmd);
        Assert.True(host.IsDoorImmune(3.5));
        Assert.Null(host.BeginHostRoomChange(new RoomCoord(0, 0), EntryDirection.North, NetVec3.Zero, NetVec3.Zero, now: 3.5));
        Assert.False(host.CanAcceptGuestDoorRequest(now: 3.5, combatLocked: false, transitionActive: false));

        // After immunity & debounce expire -> accepted cleanly
        Assert.True(host.CanAcceptGuestDoorRequest(now: 4.5, combatLocked: false, transitionActive: false));
    }

    [Fact]
    public void EliminatesRoomPingPong()
    {
        using var _ = new MutantScope();
        AssertEliminatesRoomPingPong();
    }

    [Fact]
    public void IgnoresDuplicateOrStaleRoomChange()
    {
        using var _ = new MutantScope();
        AssertIgnoresDuplicateOrStaleRoomChange();
    }

    [Fact]
    public void SuppressesSnapshotApplicationDuringTransition()
    {
        using var _ = new MutantScope();
        AssertSuppressesSnapshotApplicationDuringTransition();
    }

    [Fact]
    public void ChurchDoorFallbackResolution()
    {
        using var _ = new MutantScope();
        AssertChurchDoorFallbackResolution();
    }

    [Fact]
    public void GuestDoorRequestDebounceAndSafety()
    {
        using var _ = new MutantScope();
        AssertGuestDoorRequestDebounceAndSafety();
    }
}
