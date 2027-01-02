using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Tests.Harness;
using Xunit;

namespace COTL_MP_Steam.Tests;

[Collection(SyncMutantsCollection.Name)]
public sealed class SpawnPointResolverTests
{
    [Theory]
    [InlineData(EntryDirection.North)]
    [InlineData(EntryDirection.West)]
    [InlineData(EntryDirection.Center)]
    public void PartyUsesDistinctSafeEntryPoints(EntryDirection direction)
    {
        var points = new List<NetVec3>();
        for (int slot = 1; slot <= 3; slot++)
        {
            var spawn = SpawnPointResolver.ResolveGuestSpawn(NetVec3.Zero, direction, NetVec3.Zero,
                TestRooms[0], 0.75f, 1.5f, slot);
            Assert.True(spawn.InBounds);
            Assert.All(points, previous => Assert.True(NetVec3.SqrDistance2D(previous, spawn.Position) > 0.25f));
            points.Add(spawn.Position);
        }
    }

    private static readonly RoomBounds2D[] TestRooms =
    {
        // Standard rectangular dungeon room
        new RoomBounds2D(-7.5f, -5.0f, 7.5f, 5.0f),
        // Tight corridor / Temple interior
        new RoomBounds2D(-3.2f, -4.5f, 3.2f, 4.5f),
        // Asymmetric octagon boss arena
        RoomBounds2D.FromPolygon(new[]
        {
            new NetVec2(-8f, -3f), new NetVec2(-4f, -7f), new NetVec2(5f, -7f), new NetVec2(9f, -2f),
            new NetVec2(8f, 4f), new NetVec2(3f, 7f), new NetVec2(-5f, 6f), new NetVec2(-9f, 2f),
        }),
        // Concave L-shaped asymmetric room
        RoomBounds2D.FromPolygon(new[]
        {
            new NetVec2(-6f, -6f), new NetVec2(6f, -6f), new NetVec2(6f, 0f),
            new NetVec2(1f, 0f), new NetVec2(1f, 6f), new NetVec2(-6f, 6f),
        }),
    };

    private static NetVec3 DoorAnchorFor(RoomBounds2D room, EntryDirection dir) => dir switch
    {
        EntryDirection.North => new NetVec3(room.Center.X, room.MaxY - 0.1f, 0f),
        EntryDirection.South => new NetVec3(room.Center.X, room.MinY + 0.1f, 0f),
        EntryDirection.East => new NetVec3(room.MaxX - 0.1f, room.Center.Y, 0f),
        EntryDirection.West => new NetVec3(room.MinX + 0.1f, room.Center.Y, 0f),
        _ => new NetVec3(room.Center.X, room.Center.Y, 0f),
    };

    internal static void AssertPropertySweep1000PrevPositionsAlwaysInBoundsAndIndependent()
    {
        var rng = new Random(133701);
        EntryDirection[] dirs =
        {
            EntryDirection.North,
            EntryDirection.East,
            EntryDirection.South,
            EntryDirection.West,
            EntryDirection.Center,
        };

        const float inset = SpawnPointResolver.DefaultInset;
        const float maxOffset = SpawnPointResolver.DefaultMaxOffset;

        for (int r = 0; r < TestRooms.Length; r++)
        {
            RoomBounds2D room = TestRooms[r];
            foreach (EntryDirection dir in dirs)
            {
                NetVec3 hostDoorSpawn = DoorAnchorFor(room, dir);
                NetVec3 safeHost = room.ClampInside(hostDoorSpawn, inset);

                // Reference resolution with origin prevGuestPos
                SpawnResolution baseline = SpawnPointResolver.ResolveGuestSpawn(
                    hostDoorSpawn, dir, NetVec3.Zero, room, inset, maxOffset);

                Assert.True(baseline.InBounds, $"Room {r} dir {dir} baseline out of bounds: {baseline.Position}");
                Assert.True(room.Contains(baseline.Position, inset), $"Room {r} dir {dir} failed Contains(inset={inset}): {baseline.Position}");
                Assert.True(NetVec3.Distance2D(baseline.Position, safeHost) <= maxOffset + 0.05f,
                    $"Room {r} dir {dir} offset {NetVec3.Distance2D(baseline.Position, safeHost):F3} exceeded maxOffset {maxOffset}");

                // Ensure guest does not land directly on the exterior door trigger threshold (outside inset margin)
                if (dir != EntryDirection.Center && room.Polygon == null)
                {
                    Assert.True(NetVec3.Distance2D(baseline.Position, hostDoorSpawn) >= 0.5f,
                        $"Room {r} dir {dir} spawned too close to door trigger: {baseline.Position} vs {hostDoorSpawn}");
                }
            }
        }

        // 1,000 random previous-room guest coordinates across [-50..+50]
        for (int i = 0; i < 1000; i++)
        {
            RoomBounds2D room = TestRooms[i % TestRooms.Length];
            EntryDirection dir = dirs[i % dirs.Length];
            NetVec3 hostSpawn = DoorAnchorFor(room, dir);
            NetVec3 prevPosA = new NetVec3((float)(rng.NextDouble() * 100.0 - 50.0), (float)(rng.NextDouble() * 100.0 - 50.0), 0f);
            NetVec3 prevPosB = new NetVec3((float)(rng.NextDouble() * 100.0 - 50.0), (float)(rng.NextDouble() * 100.0 - 50.0), 0f);

            var resA = SpawnPointResolver.ResolveGuestSpawn(hostSpawn, dir, prevPosA, room, inset, maxOffset);
            var resB = SpawnPointResolver.ResolveGuestSpawn(hostSpawn, dir, prevPosB, room, inset, maxOffset);

            Assert.True(resA.InBounds, $"Iteration {i}: resolved {resA.Position} OOB for prevPos={prevPosA}");
            Assert.True(room.Contains(resA.Position, inset), $"Iteration {i}: Contains failed at {resA.Position}");
            Assert.Equal(resA.Position, resB.Position);
        }
    }

    [Fact]
    public void PropertySweep1000PrevPositions_AlwaysInBoundsAndIndependent()
    {
        using var _ = new MutantScope();
        AssertPropertySweep1000PrevPositionsAlwaysInBoundsAndIndependent();
    }
}
