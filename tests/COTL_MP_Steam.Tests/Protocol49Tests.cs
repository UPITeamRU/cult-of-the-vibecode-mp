using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using Xunit;

namespace COTL_MP_Steam.Tests;

public sealed class Protocol49Tests
{
    private const string Swordsman = "Enemy Forest Swordsman(Clone)";

    [Fact]
    public void PlantingSuppressesOnlyOneMatchingLocalDebit()
    {
        var debit = new PendingSeedDebit();
        debit.Expect(44, 10);
        Assert.False(debit.Consume(44, 11, -1, 0));
        Assert.False(debit.Consume(44, 10, 1, 0));
        Assert.False(debit.Consume(44, 10, -1, 1));
        Assert.True(debit.Consume(44, 10, -1, 0));
        Assert.False(debit.Consume(44, 10, -1, 0));
        debit.Expect(45, 10);
        Assert.False(debit.Consume(46, 10, -1, 0));
        debit.Expect(46, 10);
        debit.Clear();
        Assert.False(debit.Consume(46, 10, -1, 0));
    }

    [Fact]
    public void ConsecutiveCatchesAndBushStepsAreIndependentButNeverReplayed()
    {
        var fish = new RoomActionSequence();
        var berries = new RoomActionSequence();
        Assert.True(fish.Accept(8, 8, 1));
        Assert.True(berries.Accept(8, 8, 1));
        Assert.False(fish.Accept(8, 8, 1));
        Assert.True(fish.Accept(8, 8, 2));
        Assert.False(berries.Accept(9, 8, 3));
        Assert.True(berries.Accept(9, 9, 2));
        Assert.False(berries.Accept(9, 9, 1));
    }

    [Fact]
    public void ReplayingOneEmptySnapshotDoesNotConfirmAnEmptyRoom()
    {
        var coverage = new RoomRosterCoverage();
        coverage.Observe(12, 5, true, true);
        coverage.Observe(12, 5.5, true, true);
        Assert.False(coverage.Confirmed(0, 5.5));
    }

    [Fact]
    public void EmptyRoomNeedsRepeatedHostConfirmationAndExpires()
    {
        var coverage = new RoomRosterCoverage();
        Assert.False(coverage.Confirmed(0, 5));
        coverage.Observe(20, 5, true, true);
        Assert.False(coverage.Confirmed(0, 5));
        coverage.Observe(21, 5.25, true, true);
        coverage.Observe(22, 5.5, true, true);
        Assert.True(coverage.Confirmed(0, 5.5));
        Assert.False(coverage.Confirmed(5, 5.5));
        Assert.False(coverage.Confirmed(0, 7));
        coverage.Observe(23, 7, false, false);
        coverage.Observe(21, 7.1, true, true);
        Assert.False(coverage.Confirmed(0, 7.1));
        coverage.Reset();
        Assert.False(coverage.Confirmed(0, 7.2));
    }

    [Fact]
    public void NewHostWaveCancelsEmptyConfirmation()
    {
        var coverage = new RoomRosterCoverage();
        coverage.Observe(1, 4, true, true);
        coverage.Observe(2, 4.5, true, true);
        Assert.True(coverage.Confirmed(0, 4.5));
        coverage.Observe(3, 4.6, false, false);
        coverage.Observe(2, 4.7, true, true);
        Assert.False(coverage.Confirmed(0, 4.7));
        coverage.Observe(4, 5, true, false);
        coverage.Observe(5, 5.5, true, false);
        Assert.True(coverage.Confirmed(0, 5.5));
        coverage.Reset();
        Assert.False(coverage.Confirmed(0, 5.5));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecycledEnemyGetsANewLifeEvenWithTheSameInstanceId(bool died)
    {
        var host = new EnemyMatchRegistry();
        var guest = new EnemyMatchRegistry();
        for (int wave = 1; wave <= 20; wave++)
        {
            var pos = new NetVec3(wave, 1, 0);
            int id = host.RegisterHostEnemy(101, Swordsman, pos, false, wave);
            Assert.Equal(wave, id);
            Assert.True(guest.OnHostEnemySpawn(id, 1, Swordsman, pos, false, wave));
            Assert.Equal(id, guest.RegisterGuestLocalEnemy(202, Swordsman, pos, false, wave));
            Assert.True(died ? host.MarkDead(id) : host.MarkGone(id));
            Assert.True(died ? guest.MarkDead(id) : guest.MarkGone(id));
            Assert.False(guest.OnHostEnemySpawn(id, 1, Swordsman, pos, false, wave));
            Assert.False(guest.UpdateHostSnapshotPos(id, 1, pos));
            Assert.False(host.TryGetNetId(101, out _));
            Assert.False(guest.TryGetNetId(202, out _));
            Assert.False(guest.TryGetLocalKey(id, out _));
            Assert.Equal(0, guest.LocalCount);
        }
    }

    [Fact]
    public void LostGuestObjectCanBeReplacedWithoutLosingTheLiveHostRecord()
    {
        var reg = new EnemyMatchRegistry();
        reg.OnHostEnemySpawn(4, 1, Swordsman, default, false, 0);
        Assert.Equal(4, reg.RegisterGuestLocalEnemy(50, Swordsman, default, false, 1));
        reg.RemoveLocal(50);
        Assert.False(reg.TryGetLocalKey(4, out _));
        Assert.True(reg.UpdateHostSnapshotPos(4, 1, new NetVec3(1, 2, 0)));
        Assert.Equal(4, reg.RegisterGuestLocalEnemy(51, Swordsman, default, false, 2));
        reg.RemoveLocal(50);
        Assert.True(reg.TryGetLocalKey(4, out int key));
        Assert.Equal(51, key);
    }

    [Fact]
    public void ExplicitFallbackDoesNotStealSiblingAtSamePosition()
    {
        var reg = new EnemyMatchRegistry();
        reg.OnHostEnemySpawn(1, 1, Swordsman, default, false, 0);
        reg.OnHostEnemySpawn(2, 1, Swordsman, default, false, 0);
        Assert.Equal(2, reg.RegisterGuestLocalEnemy(11, Swordsman, default, false, 1, requestedNetId: 2));
        Assert.Equal(1, reg.RegisterGuestLocalEnemy(12, Swordsman, default, false, 1));
        Assert.Equal(0, reg.ReconcileAll());
    }

    [Fact]
    public void ResetWithinSameEpochDoesNotReuseNetworkIds()
    {
        var reg = new EnemyMatchRegistry();
        reg.AdvanceEpoch(5);
        int old = reg.RegisterHostEnemy(1, Swordsman, default, false, 1);
        reg.AdvanceEpoch(5);
        Assert.NotEqual(old, reg.RegisterHostEnemy(1, Swordsman, default, false, 2));
        reg.Clear();
        Assert.Equal(1u, reg.RoomEpoch);
    }

    [Fact]
    public void ChestRetriesCannotSpendTheNextDepositOrCrossRooms()
    {
        var requests = new RoomActionSequence();
        Assert.True(requests.Accept(1, 1, 1));
        Assert.False(requests.Accept(1, 1, 1));
        Assert.True(requests.Accept(1, 1, 2));
        Assert.False(requests.Accept(1, 1, 1));
        Assert.False(requests.Accept(2, 1, 3));
        Assert.True(requests.Accept(2, 2, 3));
        Assert.False(requests.Accept(2, 2, 0));
    }
}
