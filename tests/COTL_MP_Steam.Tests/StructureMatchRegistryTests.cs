using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Tests.Harness;
using Xunit;

namespace COTL_MP_Steam.Tests;

[Collection(SyncMutantsCollection.Name)]
public sealed class StructureMatchRegistryTests
{
    private const int BerryBushType = 12;
    private const int TreeType = 14;
    private const int CookingFireType = 33;

    internal static void AssertMatchesStructureByIdThenSpatialTolerance()
    {
        var reg = new StructureMatchRegistry();
        // Guest has BERRY_BUSH (id=25) at slightly shifted coordinates (1.4u away from host pos -> breaks legacy 0.75u radius!)
        reg.Upsert(new StructureRecord(structureId: 25, BerryBushType, new NetVec3(-2.63f, -2.08f, 0f), isSite: false));
        reg.Upsert(new StructureRecord(structureId: 26, BerryBushType, new NetVec3(-1.50f, -2.08f, 0f), isSite: false));

        // 1) Primary match by authoritative StructureID (id=25) wins even though id=26 is spatially closer!
        Assert.True(reg.TryMatch(hostStructureId: 25, BerryBushType, new NetVec3(-1.23f, -2.08f, 0f), out var matchedById));
        Assert.Equal(25, matchedById.StructureId);

        // 2) Spatial tolerance fallback (<= 2.5u) when host ID is unknown (0) or differs
        Assert.True(reg.TryMatch(hostStructureId: 0, BerryBushType, new NetVec3(-3.80f, -2.08f, 0f), out var matchedByRadius));
        Assert.Equal(25, matchedByRadius.StructureId);
    }

    internal static void AssertSuppressesDoubleRemovalBetweenSimAndPlayer()
    {
        var reg = new StructureMatchRegistry();
        var treePos = new NetVec3(5.13f, -14.10f, 0f);
        reg.Upsert(new StructureRecord(structureId: 31, TreeType, treePos, isSite: false));

        // Local sim removes tree first and records tombstone
        reg.MarkRemoved(31, TreeType, treePos, now: 10.0);
        Assert.Equal(0, reg.Count);

        // Host's StructureRemoved arrives 120ms later -> recognized as already tombstoned (no warning / ghost)
        Assert.True(reg.IsTombstoned(31, TreeType, treePos, now: 10.12));
        Assert.False(reg.TryMatch(31, TreeType, treePos, out _));

        // After tombstone TTL (30s) expires -> pruned cleanly
        Assert.False(reg.IsTombstoned(31, TreeType, treePos, now: 41.0));
    }

    internal static void AssertOutOfOrderStructureDataQueuedUntilSpawned()
    {
        var reg = new StructureMatchRegistry();
        var firePos = new NetVec3(-3.35f, -8.44f, 0f);
        byte[] payload = { 1, 2, 3, 4, 5 };

        // StructureData arrives 100ms BEFORE StructurePlaced
        Assert.False(reg.TryMatch(88, CookingFireType, firePos, out _));
        reg.QueuePendingData(88, CookingFireType, firePos, payload, now: 5.0);
        Assert.Equal(1, reg.PendingDataCount);

        // StructurePlaced arrives -> upsert & dequeue pending StructureData cleanly
        reg.Upsert(new StructureRecord(88, CookingFireType, firePos, isSite: false));
        Assert.True(reg.TryDequeuePendingData(88, CookingFireType, firePos, out byte[]? dequeued));
        Assert.Equal(payload, dequeued);
        Assert.Equal(0, reg.PendingDataCount);
    }

    internal static void AssertRefusedPlacementRollsBackCleanly()
    {
        var reg = new StructureMatchRegistry();
        var keepPos = new NetVec3(1f, 1f, 0f);
        var refusedPos = new NetVec3(4f, -3f, 0f);

        reg.Upsert(new StructureRecord(10, CookingFireType, keepPos, isSite: false));
        reg.Upsert(new StructureRecord(99, CookingFireType, refusedPos, isSite: true));
        Assert.Equal(2, reg.Count);

        // Host sends StructureRefused for optimistic buildsite at refusedPos
        Assert.True(reg.TryMatch(0, CookingFireType, refusedPos, out var site, isSite: true));
        Assert.Equal(99, site.StructureId);
        Assert.True(reg.RemoveLocal(site.StructureId));

        // Remaining structure intact
        Assert.Equal(1, reg.Count);
        Assert.True(reg.TryMatch(10, CookingFireType, keepPos, out var intact));
        Assert.Equal(10, intact.StructureId);
    }

    [Fact]
    public void MatchesStructureByIdThenSpatialTolerance()
    {
        using var _ = new MutantScope();
        AssertMatchesStructureByIdThenSpatialTolerance();
    }

    [Fact]
    public void SuppressesDoubleRemovalBetweenSimAndPlayer()
    {
        using var _ = new MutantScope();
        AssertSuppressesDoubleRemovalBetweenSimAndPlayer();
    }

    [Fact]
    public void OutOfOrderStructureDataQueuedUntilSpawned()
    {
        using var _ = new MutantScope();
        AssertOutOfOrderStructureDataQueuedUntilSpawned();
    }

    [Fact]
    public void RefusedPlacementRollsBackCleanly()
    {
        using var _ = new MutantScope();
        AssertRefusedPlacementRollsBackCleanly();
    }
}
