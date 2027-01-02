using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using Xunit;

namespace COTL_MP_Steam.Tests;

public sealed class Protocol51Tests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SceneAndWorldJoinOnceAfterPreviousFade(bool bulkFirst)
    {
        var gate = new SceneHandoff<string>();
        var applied = new List<string>();
        if (bulkFirst) gate.Receive(2, "world");
        else gate.Announce(2, applied.Add);
        Assert.True(gate.Pending);
        Assert.False(gate.TryStart(false));
        if (bulkFirst) gate.Announce(2, applied.Add);
        else gate.Receive(2, "world");
        Assert.False(gate.TryStart(true));
        Assert.Empty(applied);
        Assert.True(gate.TryStart(false));
        Assert.False(gate.Announce(2, applied.Add));
        gate.Receive(2, "duplicate");
        Assert.False(gate.Pending);
        Assert.False(gate.TryStart(false));
        Assert.Equal(new[] { "world" }, applied);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OverlapCannotApplyAnObsoleteSave(bool newestBulkFirst)
    {
        var gate = new SceneHandoff<string>();
        var applied = new List<string>();
        gate.Announce(2, _ => throw new InvalidOperationException("cancelled scene"));
        if (newestBulkFirst) gate.Receive(4, "latest");
        else gate.Announce(4, applied.Add);
        gate.Receive(2, "old");
        Assert.False(gate.Announce(3, applied.Add));
        Assert.False(gate.TryStart(false));
        if (newestBulkFirst) gate.Announce(4, applied.Add);
        else gate.Receive(4, "latest");
        Assert.True(gate.TryStart(false));
        Assert.Equal(new[] { "latest" }, applied);
        gate.Receive(5, "other session");
        gate.Reset();
        Assert.True(gate.Announce(2, applied.Add));
        Assert.False(gate.TryStart(false));
    }

    private static RoomChangeCommand Command(uint epoch, int x) =>
        new(epoch, new RoomCoord(x, 0), EntryDirection.West, default, default,
            new RoomCoord(x - 1, 0), teleport: true, hasHostSpawn: true);

    [Fact]
    public void TimeoutPromotesOnlyTheNewestCommandAndNeverCancelsItsSuccessor()
    {
        var state = new RoomTransitionStateMachine();
        Assert.True(state.OnHostRoomChange(Command(2, 1), 0, out _));
        Assert.False(state.OnHostRoomChange(Command(3, 2), 1, out _));
        Assert.False(state.OnHostRoomChange(Command(4, 3), 2, out _));
        Assert.True(state.ShouldBufferSnapshot(4));
        Assert.True(state.CancelGuestPlacement(2, out var next));
        Assert.Equal(4u, next!.Value.Epoch);
        Assert.Equal(new RoomCoord(2, 0), next.Value.Previous);
        Assert.True(next.Value.Teleport && next.Value.HasHostSpawn);
        Assert.False(state.CancelGuestPlacement(2, out _));
        Assert.Equal(4u, state.PendingEpoch);
        Assert.True(state.CancelGuestPlacement(4, out next));
        Assert.Null(next);
        Assert.Equal(1u, state.CurrentEpoch);
        Assert.True(state.ShouldAcceptSnapshot(1));
        Assert.Equal(RoomTransitionPhase.Idle, state.Phase);
    }

    [Fact]
    public void SameRoomBounceAdoptsLatestEpochWithoutSecondFade()
    {
        var state = new RoomTransitionStateMachine();
        state.OnHostRoomChange(Command(2, 1), 0, out _);
        state.OnHostRoomChange(Command(3, 2), 1, out _);
        state.OnHostRoomChange(Command(4, 1), 2, out _);
        Assert.False(state.CompleteGuestRoomPlacement(2, new RoomCoord(1, 0), 3, out _));
        Assert.True(state.ShouldAcceptSnapshot(4));
        Assert.False(state.ShouldAcceptSnapshot(2));
    }

    [Theory]
    [InlineData(3, 2, 0, 999, EntryDirection.South)]
    [InlineData(int.MaxValue, 2, int.MinValue + 1, 2, EntryDirection.East)]
    [InlineData(0, 0, int.MinValue + 1, int.MinValue + 1, EntryDirection.North)]
    [InlineData(-1, 0, 0, 0, EntryDirection.West)]
    public void DoorDirectionUsesDominantAxisWithoutOverflow(int fromX, int fromY, int x, int y, EntryDirection expected)
    {
        Assert.Equal(expected, RoomTransitionStateMachine.InferEntryDirection(fromX, fromY, x, y));
    }

    [Fact]
    public void InactiveDoorCannotShadowAnActiveOne()
    {
        var doors = new[]
        {
            new DoorCandidate(1, default, false, 1),
            new DoorCandidate(1, new NetVec3(3, 0, 0), true, 2)
        };
        Assert.Equal(2, RoomTransitionStateMachine.ResolveBaseDoor(1, default, doors).MatchedIndex);
    }

    [Fact]
    public void OffsetRoomHonorsHolesAndDisconnectedIslands()
    {
        static NetVec2[] Box(float left, float bottom, float right, float top) =>
            [new(left, bottom), new(left, top), new(right, top), new(right, bottom)];
        var floor = RoomBounds2D.FromPaths(new[]
        {
            Box(104, 4, 106, 6), Box(100, 0, 110, 10), Box(115, 0, 118, 5)
        });
        var hole = new NetVec2(105, 5);
        Assert.False(floor.Contains(hole));
        Assert.False(floor.Contains(new NetVec2(112, 3)));
        Assert.True(floor.Contains(new NetVec2(116, 2), 0.75f));
        var safe = floor.ClampInside(hole, 0.75f);
        Assert.True(floor.Contains(safe, 0.75f));
        Assert.InRange(NetVec2.Distance(safe, hole), 1.74f, 1.8f);
    }

    [Fact]
    public void ValidEntranceNearEdgeIsNotPulledToOrigin()
    {
        var floor = RoomBounds2D.FromPolygon([new(-6,-12), new(9,-12), new(9,5), new(2,5),
            new(2,-2), new(-2,-2), new(-2,5), new(-6,5)]);
        var entrance = new NetVec2(-0.5f, -11f);
        Assert.Equal(entrance, floor.ClampInside(entrance, 0.75f));
        Assert.False(floor.Contains(NetVec2.Zero));
        Assert.True(floor.Contains(floor.ClampInside(NetVec2.Zero, 0.75f), 0.75f));
    }

    [Fact]
    public void ReversalsAndScriptedMotionPreserveTheLatestNetworkTarget()
    {
        var smoother = new SnapshotSmoother();
        SnapshotSample Sample(uint seq, float x, float speed) =>
            new(seq, 1, seq / 60d, new NetVec3(x, 0, 0), new NetVec2(speed, 0), 0, 0, 0, true);
        smoother.Apply(Sample(1, 0, 4), 1);
        smoother.Apply(Sample(2, -0.05f, -4), 1.01);
        Assert.Equal(NetVec2.Zero, smoother.SmoothedVelocity);
        smoother.Apply(Sample(3, 0.1f, 500), 1.02);
        Assert.Equal(NetVec2.Zero, smoother.SmoothedVelocity);
        smoother.ObserveScriptedPosition(new NetVec3(-1, 0, 0));
        Assert.Equal(0.1f, smoother.TargetPosition.X);
        Assert.False(smoother.Apply(Sample(2, 2, 2), 1.05));
        Assert.True(smoother.Step(1.1, 0.1f).X > -1f);
    }
}
