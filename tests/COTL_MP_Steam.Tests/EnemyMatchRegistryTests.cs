using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Tests.Harness;
using Xunit;

namespace COTL_MP_Steam.Tests;

[Collection(SyncMutantsCollection.Name)]
public sealed class EnemyMatchRegistryTests
{
    internal static void AssertHostAssignedIdSurvivesSpawnDriftAndLiveMovement()
    {
        var hostReg = new EnemyMatchRegistry();
        var guestReg = new EnemyMatchRegistry();
        hostReg.AdvanceEpoch(3);
        guestReg.AdvanceEpoch(3);

        // Host spawns Forest Mama Chaser Worm at (0.82, 0.91)
        int hostNetId = hostReg.RegisterHostEnemy(localKey: 101, "Enemy Forest Mama Chaser Worm", new NetVec3(0.82f, 0.91f, 0f), isBoss: true, now: 1.0);
        Assert.True(guestReg.OnHostEnemySpawn(hostNetId, roomEpoch: 3, "Enemy Forest Mama Chaser Worm", new NetVec3(0.82f, 0.91f, 0f), isBoss: true, now: 1.06));

        // Host's boss moves 5 units away BEFORE guest finishes instantiating its local copy!
        Assert.True(guestReg.UpdateHostSnapshotPos(hostNetId, roomEpoch: 3, new NetVec3(5.90f, -2.10f, 0f)));

        // Guest spawns its local copy shifted by (0.35, -0.40) crossing the legacy 0.5u FNV rounding boundary
        int? matched = guestReg.RegisterGuestLocalEnemy(localKey: 501, "Enemy Forest Mama Chaser Worm", new NetVec3(1.17f, 0.51f, 0f), isBoss: true, now: 1.40);

        Assert.Equal(hostNetId, matched);
        Assert.True(guestReg.TryGetLocalKey(hostNetId, out int localKey) && localKey == 501);
        Assert.Equal(1, guestReg.CountBoundActiveBosses());
    }

    internal static void AssertBossNeverHiddenByOrphanTimer()
    {
        var guestReg = new EnemyMatchRegistry();
        guestReg.AdvanceEpoch(4);

        // Guest spawns a boss locally while host spawn packet is delayed > 10s (packet loss / BossIntro cutscene)
        guestReg.RegisterGuestLocalEnemy(localKey: 777, "Enemy Forest Mama Chaser Worm", new NetVec3(0f, 1f, 0f), isBoss: true, now: 0.0);

        // After 12 seconds (> 4s OrphanSeconds), boss MUST NEVER be hidden!
        bool shouldHide = guestReg.ShouldHideOrphan(localKey: 777, now: 12.0, orphanSeconds: 4.0);
        Assert.False(shouldHide);
        Assert.Equal(0, guestReg.CountHiddenOrphans());
    }

    internal static void AssertBossSummonsMatchedRapidly1To1()
    {
        var hostReg = new EnemyMatchRegistry();
        var guestReg = new EnemyMatchRegistry();
        hostReg.AdvanceEpoch(5);
        guestReg.AdvanceEpoch(5);

        NetVec3[] hostPositions =
        {
            new NetVec3(-0.80f, 2.77f, 0f),
            new NetVec3(-3.46f, -2.52f, 0f),
            new NetVec3(0.51f, -1.82f, 0f),
            new NetVec3(0.57f, -4.55f, 0f),
        };
        int[] hostIds = new int[4];
        for (int i = 0; i < 4; i++)
        {
            hostIds[i] = hostReg.RegisterHostEnemy(200 + i, "Enemy Forest Chaser Worm - Spawned", hostPositions[i], isBoss: false, now: 10.0);
            guestReg.OnHostEnemySpawn(hostIds[i], 5, "Enemy Forest Chaser Worm - Spawned", hostPositions[i], isBoss: false, now: 10.05);
        }

        // Guest spawns all 4 worms slightly offset (0.3u..0.5u) in reverse order
        int[] guestKeys = { 903, 902, 901, 900 };
        NetVec3[] guestOffsets =
        {
            new NetVec3(0.32f, -0.28f, 0f),
            new NetVec3(-0.35f, 0.25f, 0f),
            new NetVec3(0.29f, 0.31f, 0f),
            new NetVec3(-0.27f, -0.34f, 0f),
        };
        for (int i = 3; i >= 0; i--)
        {
            guestReg.RegisterGuestLocalEnemy(guestKeys[3 - i], "Enemy Forest Chaser Worm - Spawned", hostPositions[i] + guestOffsets[i], isBoss: false, now: 10.12);
        }

        // Verify exact 1-to-1 min-distance matching for all 4 summons with zero collisions and zero orphans
        var boundNetIds = new HashSet<int>();
        for (int i = 0; i < 4; i++)
        {
            Assert.True(guestReg.TryGetLocalKey(hostIds[i], out int localKey));
            Assert.Equal(guestKeys[3 - i], localKey);
            Assert.True(boundNetIds.Add(hostIds[i]));
            Assert.False(guestReg.ShouldHideOrphan(localKey, now: 20.0));
        }
        Assert.Equal(4, boundNetIds.Count);
        Assert.Equal(0, guestReg.CountHiddenOrphans());
    }

    internal static void AssertEnemyDeathAndRecycleIdempotent()
    {
        var reg = new EnemyMatchRegistry();
        reg.AdvanceEpoch(2);
        int id = reg.RegisterHostEnemy(10, "Enemy Swordsman", new NetVec3(1f, 1f, 0f), isBoss: false, now: 0.0);

        Assert.True(reg.MarkDead(id));
        Assert.False(reg.MarkDead(id)); // duplicate EnemyDied -> no-op
        Assert.False(reg.MarkGone(id)); // EnemyGone after death -> no-op
        Assert.False(reg.OnHostEnemySpawn(id, 2, "Enemy Swordsman", new NetVec3(1f, 1f, 0f), isBoss: false, now: 1.0));
    }

    internal static void AssertRoomEpochClearsPreviousRoomRegistry()
    {
        var reg = new EnemyMatchRegistry();
        reg.AdvanceEpoch(1);
        int id1 = reg.RegisterHostEnemy(10, "Enemy Archer", new NetVec3(2f, 2f, 0f), isBoss: false, now: 0.0);
        Assert.Equal(1, reg.HostCount);

        reg.AdvanceEpoch(2);
        Assert.Equal(0, reg.HostCount);
        Assert.Equal(0, reg.LocalCount);
        // Stale epoch 1 spawn packet arriving after epoch 2 is rejected
        Assert.False(reg.OnHostEnemySpawn(id1, roomEpoch: 1, "Enemy Archer", new NetVec3(2f, 2f, 0f), isBoss: false, now: 1.0));
    }

    [Fact]
    public void HostAssignedIdSurvivesSpawnDrift()
    {
        using var _ = new MutantScope();
        AssertHostAssignedIdSurvivesSpawnDriftAndLiveMovement();
    }

    [Fact]
    public void BossNeverHiddenByOrphanTimer()
    {
        using var _ = new MutantScope();
        AssertBossNeverHiddenByOrphanTimer();
    }

    [Fact]
    public void BossSummonsMatchedRapidly()
    {
        using var _ = new MutantScope();
        AssertBossSummonsMatchedRapidly1To1();
    }

    [Fact]
    public void EnemyDeathAndRecycleIdempotent()
    {
        using var _ = new MutantScope();
        AssertEnemyDeathAndRecycleIdempotent();
    }

    [Fact]
    public void RoomEpochClearsPreviousRoomRegistry()
    {
        using var _ = new MutantScope();
        AssertRoomEpochClearsPreviousRoomRegistry();
    }

    [Fact]
    public void NumberedAndClonePrefabNamesNormalizeAndMatch()
    {
        using var _ = new MutantScope();
        Assert.Equal("Enemy Forest Hopper", EnemyMatchRegistry.NormalizePrefabName("Enemy Forest Hopper (8)"));
        Assert.Equal("Enemy Forest Scamp", EnemyMatchRegistry.NormalizePrefabName("Enemy Forest Scamp (3)(Clone)"));
        Assert.Equal("Enemy Forest Turret", EnemyMatchRegistry.NormalizePrefabName("Enemy Forest Turret(Clone) (2)"));

        var hostReg = new EnemyMatchRegistry();
        var guestReg = new EnemyMatchRegistry();
        hostReg.AdvanceEpoch(7);
        guestReg.AdvanceEpoch(7);

        int id1 = hostReg.RegisterHostEnemy(10, "Enemy Forest Hopper (1)", new NetVec3(1f, 2f, 0f), isBoss: false, now: 1.0);
        int id2 = hostReg.RegisterHostEnemy(11, "Enemy Forest Scamp (5)", new NetVec3(-3f, 1f, 0f), isBoss: false, now: 1.0);

        Assert.True(guestReg.OnHostEnemySpawn(id1, 7, "Enemy Forest Hopper (1)", new NetVec3(1f, 2f, 0f), isBoss: false, now: 1.05));
        Assert.True(guestReg.OnHostEnemySpawn(id2, 7, "Enemy Forest Scamp (5)", new NetVec3(-3f, 1f, 0f), isBoss: false, now: 1.05));

        int? m1 = guestReg.RegisterGuestLocalEnemy(901, "Enemy Forest Hopper (8)", new NetVec3(1.5f, 2.2f, 0f), isBoss: false, now: 1.2);
        int? m2 = guestReg.RegisterGuestLocalEnemy(902, "Enemy Forest Scamp (2)", new NetVec3(-2.6f, 1.1f, 0f), isBoss: false, now: 1.2);

        Assert.Equal(id1, m1);
        Assert.Equal(id2, m2);
        Assert.Equal(0, guestReg.CountHiddenOrphans());
    }

    [Fact]
    public void ClearLocalRecordsOnlyPreservesHostSpawnsArrivedDuringFade()
    {
        using var _ = new MutantScope();
        var guestReg = new EnemyMatchRegistry();
        guestReg.AdvanceEpoch(10);

        // Host spawns arrive while guest is still in the 0.45s fade transition
        Assert.True(guestReg.OnHostEnemySpawn(41, 10, "Enemy Forest Turret", new NetVec3(2f, 0f, 0f), isBoss: false, now: 1.0));
        Assert.True(guestReg.OnHostEnemySpawn(42, 10, "Enemy Forest Hopper", new NetVec3(-2f, 0f, 0f), isBoss: false, now: 1.0));

        // Guest OnBiomeLeftRoom runs and must clear only stale local entries, NOT host records
        guestReg.ClearLocalRecordsOnly();
        Assert.Equal(2, guestReg.HostCount);
        Assert.Equal(0, guestReg.LocalCount);

        // Now Guest instantiates its local room enemies — they must match 1-to-1
        Assert.Equal(41, guestReg.RegisterGuestLocalEnemy(301, "Enemy Forest Turret (1)", new NetVec3(2.1f, 0.2f, 0f), isBoss: false, now: 1.5));
        Assert.Equal(42, guestReg.RegisterGuestLocalEnemy(302, "Enemy Forest Hopper", new NetVec3(-1.9f, -0.1f, 0f), isBoss: false, now: 1.5));
    }

    [Fact]
    public void Pass2RoomWideFallbackMatchesSamePrefabBeyondRadius()
    {
        using var _ = new MutantScope();
        var guestReg = new EnemyMatchRegistry();
        guestReg.AdvanceEpoch(11);

        // Host enemy has already sprinted 14u across the room before guest finishes loading
        Assert.True(guestReg.OnHostEnemySpawn(77, 11, "Enemy Forest Hopper Burp", new NetVec3(12f, 8f, 0f), isBoss: false, now: 2.0));
        int? matched = guestReg.RegisterGuestLocalEnemy(601, "Enemy Forest Hopper Burp (2)", new NetVec3(-2f, -1f, 0f), isBoss: false, now: 2.3, maxMatchRadius: 8f);

        Assert.Equal(77, matched);
        Assert.False(guestReg.ShouldHideOrphan(601, now: 10.0));
    }

    [Fact]
    public void ReconcileNeverResurrectsHiddenOrphan()
    {
        using var scope = new MutantScope();
        var guestReg = new EnemyMatchRegistry();
        guestReg.AdvanceEpoch(12);

        // Guest spawns an extra local enemy that has no matching host spawn and is hidden as an orphan.
        Assert.Null(guestReg.RegisterGuestLocalEnemy(701, "Enemy Forest Hopper", new NetVec3(0f, 0f, 0f), isBoss: false, now: 0.0));
        Assert.True(guestReg.ShouldHideOrphan(701, now: 5.0, orphanSeconds: 4.0));
        Assert.Equal(1, guestReg.CountHiddenOrphans());

        // Later the host summons the same prefab both nearby (pass1 range) and across the room (pass2 range).
        Assert.True(guestReg.OnHostEnemySpawn(81, 12, "Enemy Forest Hopper", new NetVec3(1f, 0f, 0f), isBoss: false, now: 6.0));
        Assert.True(guestReg.OnHostEnemySpawn(82, 12, "Enemy Forest Hopper", new NetVec3(12f, 0f, 0f), isBoss: false, now: 6.0));

        Assert.Equal(0, guestReg.ReconcileAll(maxMatchRadius: 8f));
        Assert.False(guestReg.TryGetNetId(701, out _));
        Assert.False(guestReg.TryGetLocalKey(81, out _));
        Assert.False(guestReg.TryGetLocalKey(82, out _));
        Assert.Equal(1, guestReg.CountHiddenOrphans());
    }

    [Fact]
    public void Pass2RejectsMatchesBeyondDistanceCapAndAllowsOrphanHide()
    {
        using var scope = new MutantScope();
        var guestReg = new EnemyMatchRegistry();
        guestReg.AdvanceEpoch(13);

        // Host enemy is 22u away (> DefaultPass2MaxRadius = 18u): must not bind to an unrelated local enemy.
        Assert.True(guestReg.OnHostEnemySpawn(91, 13, "Enemy Forest Scamp", new NetVec3(22f, 0f, 0f), isBoss: false, now: 0.0));
        Assert.Null(guestReg.RegisterGuestLocalEnemy(711, "Enemy Forest Scamp", new NetVec3(0f, 0f, 0f), isBoss: false, now: 0.2, maxMatchRadius: 8f));
        Assert.Equal(0, guestReg.ReconcileAll(maxMatchRadius: 8f));

        // Because the distant host spawn is outside pass2 range, the unbound local enemy can still be hidden as an orphan.
        Assert.True(guestReg.ShouldHideOrphan(711, now: 5.0, orphanSeconds: 4.0));
    }

    [Fact]
    public void BossFallbackNeverMixesBossWithRegularEnemy()
    {
        using var scope = new MutantScope();
        var guestReg = new EnemyMatchRegistry();
        guestReg.AdvanceEpoch(14);

        // Same prefab name used by both a boss and a regular enemy: neither pass1 nor pass2 may cross-bind them.
        Assert.True(guestReg.OnHostEnemySpawn(101, 14, "Enemy Bat", new NetVec3(0f, 0f, 0f), isBoss: true, now: 0.0));
        Assert.Null(guestReg.RegisterGuestLocalEnemy(801, "Enemy Bat", new NetVec3(0.2f, 0f, 0f), isBoss: false, now: 0.1));
        Assert.Equal(0, guestReg.ReconcileAll(maxMatchRadius: 8f));
        Assert.False(guestReg.TryGetNetId(801, out _));

        // Reverse direction: local boss must not bind to regular host enemy either.
        Assert.True(guestReg.OnHostEnemySpawn(102, 14, "Enemy Bat", new NetVec3(20f, 0f, 0f), isBoss: false, now: 0.2));
        Assert.Equal(101, guestReg.RegisterGuestLocalEnemy(802, "Enemy Bat", new NetVec3(19.9f, 0f, 0f), isBoss: true, now: 0.3));

        // Boss bound to boss (101 <-> 802 across room via bossFallback); regular local (801) stayed separate from host boss.
        Assert.True(guestReg.TryGetLocalKey(101, out int bossLocal) && bossLocal == 802);
        Assert.False(guestReg.TryGetNetId(801, out _));
        Assert.True(guestReg.ShouldHideOrphan(801, now: 5.0, orphanSeconds: 4.0));
    }
}
