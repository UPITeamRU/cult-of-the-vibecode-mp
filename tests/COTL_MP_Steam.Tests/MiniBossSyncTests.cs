using COTL_MP_Steam.Core.Sync;
using Xunit;

namespace COTL_MP_Steam.Tests;

public sealed class MiniBossSyncTests
{
    private const string Bat = "Enemy Forest Miniboss Bat";
    private const string Boss = "Forest Boss";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RoomActorWinsOverSamePrefabAndResends(bool hostFirst)
    {
        var guest = new EnemyMatchRegistry();
        guest.AdvanceEpoch(54);
        string slot = MiniBossProgress.SlotKey(Boss, 0);
        Assert.True(MiniBossProgress.IsSlot(slot));
        Assert.False(MiniBossProgress.IsSlot(Bat));
        guest.RegisterGuestLocalEnemy(101, Bat, default, true, 0);
        if (hostFirst)
            guest.OnHostEnemySpawn(17, 54, slot, default, true, 0);
        Assert.False(guest.TryGetLocalKey(17, out _));
        guest.RegisterGuestLocalEnemy(102, MiniBossProgress.SlotKey(Boss + "(Clone)", 0), default, true, 4);
        guest.OnHostEnemySpawn(17, 54, slot, default, true, 5);
        guest.ReconcileAll();
        Assert.True(guest.TryGetLocalKey(17, out int actor));
        Assert.Equal(102, actor);
        Assert.False(guest.TryGetNetId(101, out _));
        Assert.Equal(1, guest.CountBoundActiveBosses());
    }

    [Fact]
    public void IdenticalBossesStayInTheirSlotsWhenSpawnOrderIsReversed()
    {
        var guest = new EnemyMatchRegistry();
        string first = MiniBossProgress.SlotKey(Boss, 0);
        string second = MiniBossProgress.SlotKey(Boss, 1);
        guest.OnHostEnemySpawn(1, 1, first, default, true, 0);
        guest.OnHostEnemySpawn(2, 1, second, default, true, 0);
        Assert.Equal(2, guest.RegisterGuestLocalEnemy(11, second, default, true, 1));
        Assert.Equal(1, guest.RegisterGuestLocalEnemy(12, first, default, true, 1));
        guest.MarkDead(1);
        Assert.True(guest.TryGetLocalKey(2, out int actor));
        Assert.Equal(11, actor);
        Assert.Equal(1, guest.CountBoundActiveBosses());
    }

    [Fact]
    public void DeathBeforeIntroIsRetainedAndAppliedOnlyOnce()
    {
        var state = new MiniBossProgress();
        Assert.True(state.Observe(53, 54, Boss, true, true, 1, false));
        Assert.False(state.Matches(53, Boss));
        Assert.True(state.Matches(54, Boss));
        Assert.True(state.Fighting);
        Assert.True(state.NeedsDeath(0));
        state.Applied(0);
        Assert.True(state.Observe(54, 54, Boss, true, true, 3, true));
        Assert.True(state.Observe(54, 54, Boss, false, false, 0, false));
        Assert.True(state.Started && state.Fighting && state.Recruited);
        Assert.False(state.NeedsDeath(0));
        Assert.True(state.NeedsDeath(1));
        Assert.False(state.NeedsDeath(32));
    }

    [Fact]
    public void LateBossDeathCannotFinishTheNextEncounter()
    {
        var state = new MiniBossProgress();
        state.Observe(54, 54, Boss, true, true, 1, true);
        state.Applied(0);
        Assert.True(state.Observe(55, 55, Boss, true, false, 0, false));
        Assert.False(state.Observe(55, 54, Boss, true, true, 1, true));
        Assert.False(state.Observe(55, 55, "Different boss", true, true, 1, true));
        Assert.False(state.Recruited || state.Fighting || state.NeedsDeath(0));
        state.Observe(55, 55, Boss, true, true, 1, false);
        Assert.True(state.NeedsDeath(0));
    }
}
