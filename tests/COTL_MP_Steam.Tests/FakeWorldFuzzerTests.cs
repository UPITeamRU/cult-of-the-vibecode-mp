using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Tests.Harness;
using Xunit;
using Xunit.Abstractions;

namespace COTL_MP_Steam.Tests;

[Collection(SyncMutantsCollection.Name)]
public sealed class FakeWorldFuzzerTests
{
    private readonly ITestOutputHelper _output;

    public FakeWorldFuzzerTests(ITestOutputHelper output)
    {
        _output = output;
    }

    // Compact wire tags for virtual fakeworld simulation
    private const byte TagPlayerSnap = 20;
    private const byte TagRoomChange = 42;
    private const byte TagRoomAck = 154;
    private const byte TagBaseDoor = 78;
    private const byte TagEnemySpawn = 82;
    private const byte TagEnemySnap = 30;
    private const byte TagEnemyDied = 32;
    private const byte TagKnockedOut = 23;
    private const byte TagRevived = 24;
    private const byte TagPlayerHealth = 22;
    private const byte TagStructPlaced = 73;
    private const byte TagStructRemoved = 75;
    private const byte TagStructData = 146;

    private static readonly RoomBounds2D[] DungeonRoomShapes =
    {
        new RoomBounds2D(-7.5f, -5.0f, 7.5f, 5.0f),
        new RoomBounds2D(-6.0f, -4.5f, 6.0f, 4.5f),
        new RoomBounds2D(-4.0f, -4.0f, 4.0f, 4.0f),
        RoomBounds2D.FromPolygon(new[]
        {
            new NetVec2(-7f, -3f), new NetVec2(-3f, -6f), new NetVec2(4f, -6f),
            new NetVec2(7f, -2f), new NetVec2(6f, 4f), new NetVec2(-5f, 5f),
        }),
    };

    private static RoomBounds2D BoundsFor(RoomCoord c)
    {
        int idx = Math.Abs(c.X * 31 + c.Y * 17) % DungeonRoomShapes.Length;
        return DungeonRoomShapes[idx];
    }

    private sealed record FuzzerSummary(
        int SessionsRun,
        int TotalRoomTransitions,
        int TotalTempleTransitions,
        int TotalBossFights,
        int TotalRevives,
        int TotalStructuresReconciled,
        float MaxConvergedPuppetError);

    private static FuzzerSummary RunSingleSeed(int seed, ChaosProfile profile, int totalTicks = 420)
    {
        var rng = new Random(seed);
        var clock = new VirtualClock();
        var wire = new VirtualChaosWire(clock, profile, seed ^ 0x5A5A5A);

        var hostTrans = new RoomTransitionStateMachine();
        var guestTrans = new RoomTransitionStateMachine();
        hostTrans.Reset(new RoomCoord(0, 0), initialEpoch: 1);
        guestTrans.Reset(new RoomCoord(0, 0), initialEpoch: 1);

        var hostEnemies = new EnemyMatchRegistry();
        var guestEnemies = new EnemyMatchRegistry();
        var hostRevive = new ReviveStateMachine();
        var guestRevive = new ReviveStateMachine();
        var hostStructs = new StructureMatchRegistry();
        var guestStructs = new StructureMatchRegistry();

        var guestHostPuppet = new SnapshotSmoother();
        var hostGuestPuppet = new SnapshotSmoother();
        guestHostPuppet.ResetForRoom(1, NetVec3.Zero);
        hostGuestPuppet.ResetForRoom(1, new NetVec3(1f, 0f, 0f));

        NetVec3 hostPos = NetVec3.Zero;
        NetVec2 hostVel = NetVec2.Zero;
        NetVec3 guestPos = new NetVec3(1f, 0f, 0f);
        NetVec2 guestVel = NetVec2.Zero;

        uint hostSnapSeq = 0;
        uint guestSnapSeq = 0;
        uint hostHealthSeq = 0;

        int roomTransitions = 0;
        int templeTransitions = 0;
        int bossFights = 0;
        int revivesIssued = 0;
        int structsReconciled = 0;
        int nextStructId = 1;
        int nextLocalEnemyKey = 1000;

        // Guest fade simulation
        double guestFadeEndsAt = -1.0;
        RoomChangeCommand? guestInFlightCmd = null;
        var guestBufferedSnaps = new List<SnapshotSample>();
        var guestBufferedSpawns = new List<(int netId, uint epoch, string prefab, NetVec3 pos, bool isBoss)>();
        int hostTransitionsSent = 0;

        void ExecuteGuestTransition(RoomChangeCommand cmd)
        {
            guestInFlightCmd = cmd;
            guestFadeEndsAt = clock.NowSeconds + 0.18;
            guestBufferedSnaps.Clear();
            guestBufferedSpawns.RemoveAll(s => s.epoch != cmd.Epoch);
        }

        void FlushBufferedSpawnsForEpoch(uint epoch)
        {
            for (int bi = guestBufferedSpawns.Count - 1; bi >= 0; bi--)
            {
                var sp = guestBufferedSpawns[bi];
                if (sp.epoch == epoch)
                {
                    guestBufferedSpawns.RemoveAt(bi);
                    if (guestEnemies.OnHostEnemySpawn(sp.netId, sp.epoch, sp.prefab, sp.pos, sp.isBoss, clock.NowSeconds))
                    {
                        float dx = (float)(rng.NextDouble() * 0.8 - 0.4);
                        float dy = (float)(rng.NextDouble() * 0.8 - 0.4);
                        guestEnemies.RegisterGuestLocalEnemy(nextLocalEnemyKey++, sp.prefab, sp.pos + new NetVec3(dx, dy, 0f), sp.isBoss, clock.NowSeconds);
                    }
                }
                else if (sp.epoch < epoch)
                {
                    guestBufferedSpawns.RemoveAt(bi);
                }
            }
        }

        // Guest packet handler
        wire.Guest.OnMessage += (_, data) =>
        {
            var r = new CoreReader(data);
            byte tag = r.ReadByte();
            switch (tag)
            {
                case TagPlayerSnap:
                {
                    uint seq = r.ReadUInt();
                    uint epoch = r.ReadUInt();
                    double st = r.ReadDouble();
                    NetVec3 pos = r.ReadVec3();
                    NetVec2 vel = r.ReadVec2();
                    var sample = new SnapshotSample(seq, epoch, st, pos, vel, 0f, 0f, 1, hasExplicitVelocity: true);
                    if (guestTrans.ShouldAcceptSnapshot(epoch))
                    {
                        guestHostPuppet.Apply(sample, clock.NowSeconds, BoundsFor(guestTrans.CurrentRoom));
                    }
                    else if (guestTrans.ShouldBufferSnapshot(epoch))
                    {
                        guestBufferedSnaps.Add(sample);
                    }
                    break;
                }
                case TagRoomChange:
                {
                    uint epoch = r.ReadUInt();
                    int x = r.ReadInt();
                    int y = r.ReadInt();
                    var dir = (EntryDirection)r.ReadByte();
                    NetVec3 hSpawn = r.ReadVec3();
                    NetVec3 gSpawn = r.ReadVec3();
                    var cmd = new RoomChangeCommand(epoch, new RoomCoord(x, y), dir, hSpawn, gSpawn);
                    if (guestTrans.OnHostRoomChange(cmd, clock.NowSeconds, out var toExec))
                    {
                        ExecuteGuestTransition(toExec);
                    }
                    break;
                }
                case TagBaseDoor:
                {
                    int dest = r.ReadInt();
                    NetVec3 doorPos = r.ReadVec3();
                    // Simulate Church door shifted > 6u or missing prefab -> must ALWAYS resolve cleanly!
                    var candidates = rng.Next(2) == 0
                        ? new[] { new DoorCandidate(dest, doorPos + new NetVec3(12f, -4f, 0f), active: true, index: 1) }
                        : Array.Empty<DoorCandidate>();
                    var match = RoomTransitionStateMachine.ResolveBaseDoor(dest, doorPos, candidates, allowManagerFallback: true);
                    Assert.True(match.Found, $"Seed {seed}: Church/Base door fallback failed!");
                    templeTransitions++;
                    break;
                }
                case TagEnemySpawn:
                {
                    int netId = r.ReadInt();
                    uint epoch = r.ReadUInt();
                    string prefab = r.ReadString();
                    NetVec3 pos = r.ReadVec3();
                    bool isBoss = r.ReadBool();
                    if (epoch > guestEnemies.RoomEpoch)
                    {
                        // Host spawned enemies in the new room while Guest is still fading -> buffer until placement!
                        guestBufferedSpawns.Add((netId, epoch, prefab, pos, isBoss));
                    }
                    else if (guestEnemies.OnHostEnemySpawn(netId, epoch, prefab, pos, isBoss, clock.NowSeconds))
                    {
                        // Guest locally spawns with deterministic drift (0.3u..0.55u)
                        float dx = (float)(rng.NextDouble() * 0.8 - 0.4);
                        float dy = (float)(rng.NextDouble() * 0.8 - 0.4);
                        guestEnemies.RegisterGuestLocalEnemy(nextLocalEnemyKey++, prefab, pos + new NetVec3(dx, dy, 0f), isBoss, clock.NowSeconds);
                    }
                    break;
                }
                case TagEnemySnap:
                {
                    int netId = r.ReadInt();
                    uint epoch = r.ReadUInt();
                    NetVec3 pos = r.ReadVec3();
                    guestEnemies.UpdateHostSnapshotPos(netId, epoch, pos);
                    break;
                }
                case TagEnemyDied:
                {
                    int netId = r.ReadInt();
                    guestEnemies.MarkDead(netId);
                    break;
                }
                case TagKnockedOut:
                {
                    byte slot = r.ReadByte();
                    guestRevive.GuestApplyKnockOut(slot);
                    break;
                }
                case TagRevived:
                {
                    byte slot = r.ReadByte();
                    float hp = r.ReadFloat();
                    uint gen = r.ReadUInt();
                    uint hSeq = r.ReadUInt();
                    guestRevive.GuestApplyRevive(slot, hp, gen, hSeq, clock.NowSeconds);
                    break;
                }
                case TagPlayerHealth:
                {
                    byte slot = r.ReadByte();
                    float hp = r.ReadFloat();
                    uint hSeq = r.ReadUInt();
                    guestRevive.GuestApplyHealthSnapshot(slot, hp, hSeq);
                    break;
                }
                case TagStructPlaced:
                {
                    int id = r.ReadInt();
                    int type = r.ReadInt();
                    NetVec3 pos = r.ReadVec3();
                    guestStructs.Upsert(new StructureRecord(id, type, pos + new NetVec3(0.9f, -0.5f, 0f), isSite: false));
                    guestStructs.TryDequeuePendingData(id, type, pos, out byte[]? _);
                    break;
                }
                case TagStructData:
                {
                    int id = r.ReadInt();
                    int type = r.ReadInt();
                    NetVec3 pos = r.ReadVec3();
                    byte[] payload = r.ReadBytes();
                    if (!guestStructs.TryMatch(id, type, pos, out StructureRecord _))
                    {
                        guestStructs.QueuePendingData(id, type, pos, payload, clock.NowSeconds);
                    }
                    break;
                }
                case TagStructRemoved:
                {
                    int id = r.ReadInt();
                    int type = r.ReadInt();
                    NetVec3 pos = r.ReadVec3();
                    if (!guestStructs.IsTombstoned(id, type, pos, clock.NowSeconds))
                    {
                        Assert.True(guestStructs.TryMatch(id, type, pos, out var matched),
                            $"Seed {seed}: unmatched StructureRemoved id={id} type={type} pos={pos}");
                        guestStructs.MarkRemoved(matched.StructureId, type, matched.Position, clock.NowSeconds);
                        structsReconciled++;
                    }
                    else if (guestStructs.TryMatch(id, type, pos, out var matchedById) && matchedById.StructureId == id)
                    {
                        // A distinct newer structure spawned near a recently removed tombstone of the same type -> still remove by exact ID!
                        guestStructs.MarkRemoved(matchedById.StructureId, type, matchedById.Position, clock.NowSeconds);
                        structsReconciled++;
                    }
                    break;
                }
            }
        };

        // Host packet handler
        wire.Host.OnMessage += (_, data) =>
        {
            var r = new CoreReader(data);
            byte tag = r.ReadByte();
            switch (tag)
            {
                case TagPlayerSnap:
                {
                    uint seq = r.ReadUInt();
                    uint epoch = r.ReadUInt();
                    double st = r.ReadDouble();
                    NetVec3 pos = r.ReadVec3();
                    NetVec2 vel = r.ReadVec2();
                    if (epoch == hostTrans.CurrentEpoch)
                    {
                        hostGuestPuppet.Apply(
                            new SnapshotSample(seq, epoch, st, pos, vel, 0f, 0f, 1, hasExplicitVelocity: true),
                            clock.NowSeconds,
                            BoundsFor(hostTrans.CurrentRoom));
                    }
                    break;
                }
                case TagRoomAck:
                {
                    uint ep = r.ReadUInt();
                    hostTrans.OnGuestRoomAck(ep);
                    break;
                }
            }
        };

        void SendPlayerSnap(bool fromHost, uint seq, uint epoch, NetVec3 pos, NetVec2 vel)
        {
            var w = new CoreWriter(48);
            w.WriteByte(TagPlayerSnap);
            w.WriteUInt(seq);
            w.WriteUInt(epoch);
            w.WriteDouble(clock.NowSeconds);
            w.WriteVec3(pos);
            w.WriteVec2(vel);
            if (fromHost) wire.Host.Send(VirtualChaosWire.GuestPeerId, w.ToArray(), reliable: false);
            else wire.Guest.Send(VirtualChaosWire.HostPeerId, w.ToArray(), reliable: false);
        }

        const double dt = 1.0 / 60.0;
        var activeHostStructs = new List<StructureRecord>();
        EntryDirection[] cardinals = { EntryDirection.North, EntryDirection.East, EntryDirection.South, EntryDirection.West };

        for (int tick = 1; tick <= totalTicks; tick++)
        {
            // During final 90 ticks (1.5s), stop motion and transitions to verify strict convergence oracles
            bool settlingPhase = tick > totalTicks - 90;
            RoomBounds2D hBounds = BoundsFor(hostTrans.CurrentRoom);
            RoomBounds2D gBounds = BoundsFor(guestTrans.CurrentRoom);

            if (!settlingPhase)
            {
                // Change random velocities / dashes every 25 ticks
                if (tick % 25 == 1)
                {
                    float speedH = rng.NextDouble() < 0.2 ? 12f : 5f;
                    float angH = (float)(rng.NextDouble() * Math.PI * 2.0);
                    hostVel = new NetVec2(MathF.Cos(angH) * speedH, MathF.Sin(angH) * speedH);

                    float speedG = rng.NextDouble() < 0.2 ? 12f : 5f;
                    float angG = (float)(rng.NextDouble() * Math.PI * 2.0);
                    guestVel = new NetVec2(MathF.Cos(angG) * speedG, MathF.Sin(angG) * speedG);
                }

                hostPos = hBounds.ClampInside(hostPos + new NetVec3(hostVel.X * (float)dt, hostVel.Y * (float)dt, 0f), 0.75f);
                if (guestTrans.Phase == RoomTransitionPhase.Idle)
                {
                    guestPos = gBounds.ClampInside(guestPos + new NetVec3(guestVel.X * (float)dt, guestVel.Y * (float)dt, 0f), 0.75f);
                }

                // Trigger room transitions (including backtracking & MidTransitionStorm stale bursts)
                if (tick % 85 == 0)
                {
                    EntryDirection dir = cardinals[rng.Next(cardinals.Length)];
                    RoomCoord nextCoord = rng.NextDouble() < 0.35
                        ? new RoomCoord(0, 0) // backtrack
                        : new RoomCoord(hostTrans.CurrentRoom.X + (dir == EntryDirection.East ? 1 : dir == EntryDirection.West ? -1 : 0),
                                        hostTrans.CurrentRoom.Y + (dir == EntryDirection.North ? 1 : dir == EntryDirection.South ? -1 : 0));

                    RoomBounds2D nextBounds = BoundsFor(nextCoord);
                    NetVec3 hSpawn = nextBounds.ClampInside(new NetVec3(nextBounds.Center.X, nextBounds.Center.Y, 0f) - new NetVec3(dir.InwardVector().X * 2f, dir.InwardVector().Y * 2f, 0f), 0.75f);
                    NetVec3 gSpawn = SpawnPointResolver.ResolveGuestSpawn(hSpawn, dir, guestPos, nextBounds).Position;

                    var cmd = hostTrans.BeginHostRoomChange(nextCoord, dir, hSpawn, gSpawn, clock.NowSeconds, force: false);
                    if (cmd.HasValue)
                    {
                        uint prevEpoch = cmd.Value.Epoch - 1;
                        hostTransitionsSent++;
                        roomTransitions++;
                        hostPos = hSpawn;
                        hostGuestPuppet.ResetForRoom(cmd.Value.Epoch, gSpawn);
                        hostEnemies.AdvanceEpoch(cmd.Value.Epoch);

                        // Inject stale pre-transition snapshots under MidTransitionStorm
                        if (profile.Name == nameof(ChaosProfile.MidTransitionStorm))
                        {
                            var staleBurst = Enumerable.Range(0, 8).Select(k =>
                            {
                                var sw = new CoreWriter(48);
                                sw.WriteByte(TagPlayerSnap);
                                sw.WriteUInt(++hostSnapSeq);
                                sw.WriteUInt(prevEpoch);
                                sw.WriteDouble(clock.NowSeconds);
                                sw.WriteVec3(new NetVec3(45f, -45f, 0f));
                                sw.WriteVec2(new NetVec2(15f, -15f));
                                return sw.ToArray();
                            });
                            wire.InjectBurst(fromHost: true, staleBurst, reliable: false, extraDelayMs: 120.0);
                        }

                        var rw = new CoreWriter(64);
                        rw.WriteByte(TagRoomChange);
                        rw.WriteUInt(cmd.Value.Epoch);
                        rw.WriteInt(cmd.Value.Target.X);
                        rw.WriteInt(cmd.Value.Target.Y);
                        rw.WriteByte((byte)cmd.Value.EntryDirection);
                        rw.WriteVec3(cmd.Value.HostSpawn);
                        rw.WriteVec3(cmd.Value.GuestSpawn);
                        wire.Host.Send(VirtualChaosWire.GuestPeerId, rw.ToArray(), reliable: true);

                        // Spawn a Boss + 4 summons in the newly entered room
                        bossFights++;
                        int bossId = hostEnemies.RegisterHostEnemy(nextLocalEnemyKey++, "Enemy Forest Mama Chaser Worm", new NetVec3(0.5f, 0.8f, 0f), isBoss: true, clock.NowSeconds);
                        SendEnemySpawn(wire, bossId, cmd.Value.Epoch, "Enemy Forest Mama Chaser Worm", new NetVec3(0.5f, 0.8f, 0f), isBoss: true);
                        for (int s = 0; s < 4; s++)
                        {
                            var sp = new NetVec3(-2f + s * 1.3f, -1.5f + (s % 2) * 2.2f, 0f);
                            int sid = hostEnemies.RegisterHostEnemy(nextLocalEnemyKey++, "Enemy Forest Chaser Worm - Spawned", sp, isBoss: false, clock.NowSeconds);
                            SendEnemySpawn(wire, sid, cmd.Value.Epoch, "Enemy Forest Chaser Worm - Spawned", sp, isBoss: false);
                        }
                    }
                }

                // Trigger Church door resolution test once per session
                if (tick == 120)
                {
                    var dw = new CoreWriter(32);
                    dw.WriteByte(TagBaseDoor);
                    dw.WriteInt(10); // Church
                    dw.WriteVec3(new NetVec3(3.00f, -6.15f, -0.29f));
                    wire.Host.Send(VirtualChaosWire.GuestPeerId, dw.ToArray(), reliable: true);
                }

                // Trigger knockout + revive + stale HP=0 race + duplicate revive attempt
                if (tick == 160 || tick == 280)
                {
                    if (hostRevive.HostTryKnockOut(slot: 1, currentHp: 0f))
                    {
                        uint staleZeroSeq = ++hostHealthSeq;
                        var kw = new CoreWriter(8);
                        kw.WriteByte(TagKnockedOut);
                        kw.WriteByte(1);
                        wire.Host.Send(VirtualChaosWire.GuestPeerId, kw.ToArray(), reliable: true);

                        // Delay an unreliable HP=0 snapshot so it races AFTER the reliable Revived packet!
                        var hw = new CoreWriter(16);
                        hw.WriteByte(TagPlayerHealth);
                        hw.WriteByte(1);
                        hw.WriteFloat(0f);
                        hw.WriteUInt(staleZeroSeq);
                        wire.InjectBurst(fromHost: true, new[] { hw.ToArray() }, reliable: false, extraDelayMs: 140.0);

                        if (hostRevive.HostTryRevive(slot: 1, wakeUpHp: 2f, currentHealthSeq: ++hostHealthSeq, clock.NowSeconds, out uint gen))
                        {
                            revivesIssued++;
                            var rvw = new CoreWriter(24);
                            rvw.WriteByte(TagRevived);
                            rvw.WriteByte(1);
                            rvw.WriteFloat(2f);
                            rvw.WriteUInt(gen);
                            rvw.WriteUInt(hostHealthSeq);
                            byte[] revBytes = rvw.ToArray();
                            // Send twice to prove exact-once dedup
                            wire.Host.Send(VirtualChaosWire.GuestPeerId, revBytes, reliable: true);
                            wire.Host.Send(VirtualChaosWire.GuestPeerId, revBytes, reliable: true);
                        }
                    }
                    // Also fire spurious alive-player wake (must be rejected on Host!)
                    hostRevive.HostTryRevive(slot: 1, wakeUpHp: 2f, currentHealthSeq: ++hostHealthSeq, clock.NowSeconds, out _);
                }

                // Trigger structure placement + out-of-order StructureData + removal
                if (tick == 50 || tick == 180)
                {
                    int sid = nextStructId++;
                    var spos = new NetVec3((float)(rng.NextDouble() * 6.0 - 3.0), (float)(rng.NextDouble() * 4.0 - 2.0), 0f);
                    var rec = new StructureRecord(sid, 12, spos, isSite: false);
                    hostStructs.Upsert(rec);
                    activeHostStructs.Add(rec);

                    // Send StructureData BEFORE StructurePlaced to test pending queue
                    var sdw = new CoreWriter(32);
                    sdw.WriteByte(TagStructData);
                    sdw.WriteInt(sid);
                    sdw.WriteInt(12);
                    sdw.WriteVec3(spos);
                    sdw.WriteBytes(new byte[] { 7, 8, 9 }, 0, 3);
                    wire.Host.Send(VirtualChaosWire.GuestPeerId, sdw.ToArray(), reliable: true);

                    var spw = new CoreWriter(32);
                    spw.WriteByte(TagStructPlaced);
                    spw.WriteInt(sid);
                    spw.WriteInt(12);
                    spw.WriteVec3(spos);
                    wire.Host.Send(VirtualChaosWire.GuestPeerId, spw.ToArray(), reliable: true);
                }
                else if ((tick == 110 || tick == 240) && activeHostStructs.Count > 0)
                {
                    var target = activeHostStructs[0];
                    activeHostStructs.RemoveAt(0);
                    hostStructs.MarkRemoved(target.StructureId, target.StructureType, target.Position, clock.NowSeconds);

                    var srw = new CoreWriter(32);
                    srw.WriteByte(TagStructRemoved);
                    srw.WriteInt(target.StructureId);
                    srw.WriteInt(target.StructureType);
                    srw.WriteVec3(target.Position);
                    wire.Host.Send(VirtualChaosWire.GuestPeerId, srw.ToArray(), reliable: true);
                }
            }
            else
            {
                hostVel = NetVec2.Zero;
                guestVel = NetVec2.Zero;
            }

            // Send player snapshots every tick (60 Hz)
            SendPlayerSnap(fromHost: true, ++hostSnapSeq, hostTrans.CurrentEpoch, hostPos, hostVel);
            if (guestTrans.Phase == RoomTransitionPhase.Idle)
            {
                SendPlayerSnap(fromHost: false, ++guestSnapSeq, guestTrans.CurrentEpoch, guestPos, guestVel);
            }

            // Complete guest fade if ready
            if (guestInFlightCmd.HasValue && clock.NowSeconds >= guestFadeEndsAt)
            {
                var finished = guestInFlightCmd.Value;
                guestInFlightCmd = null;
                RoomBounds2D targetBounds = BoundsFor(finished.Target);

                // Resolve guest spawn strictly inside targetBounds, independent of previous guestPos
                var resolved = SpawnPointResolver.ResolveGuestSpawn(finished.HostSpawn, finished.EntryDirection, guestPos, targetBounds);

                // ORACLE 1: Zero OOB Spawns
                Assert.True(resolved.InBounds, $"Seed {seed}: OOB spawn at {resolved.Position} in room {finished.Target}!");
                Assert.True(targetBounds.Contains(resolved.Position, SpawnPointResolver.DefaultInset),
                    $"Seed {seed}: guest spawn {resolved.Position} violated inset bounds!");

                guestPos = resolved.Position;
                guestHostPuppet.ResetForRoom(finished.Epoch, finished.HostSpawn);
                guestEnemies.AdvanceEpoch(finished.Epoch);
                FlushBufferedSpawnsForEpoch(finished.Epoch);

                bool hasCoalesced = guestTrans.CompleteGuestRoomPlacement(finished.Epoch, finished.Target, clock.NowSeconds, out var nextCmd);
                if (hasCoalesced && nextCmd.HasValue)
                {
                    ExecuteGuestTransition(nextCmd.Value);
                }
                else
                {
                    // Apply buffered snapshots belonging to this settled epoch
                    foreach (var s in guestBufferedSnaps)
                    {
                        if (guestTrans.ShouldAcceptSnapshot(s.RoomEpoch))
                            guestHostPuppet.Apply(s, clock.NowSeconds, targetBounds);
                    }
                    guestBufferedSnaps.Clear();

                    var ack = new CoreWriter(16);
                    ack.WriteByte(TagRoomAck);
                    ack.WriteUInt(guestTrans.CurrentEpoch);
                    wire.Guest.Send(VirtualChaosWire.HostPeerId, ack.ToArray(), reliable: true);
                }
            }

            wire.Step(dt);
            guestHostPuppet.Step(clock.NowSeconds, (float)dt, BoundsFor(guestTrans.CurrentRoom));
            hostGuestPuppet.Step(clock.NowSeconds, (float)dt, BoundsFor(hostTrans.CurrentRoom));
        }

        // Final drain + smooth settle with clean final steady snapshots
        wire.SetProfile(ChaosProfile.CleanLan);
        for (int i = 0; i < 90; i++)
        {
            if (guestInFlightCmd.HasValue && clock.NowSeconds >= guestFadeEndsAt)
            {
                var finished = guestInFlightCmd.Value;
                guestInFlightCmd = null;
                RoomBounds2D tb = BoundsFor(finished.Target);
                var resolved = SpawnPointResolver.ResolveGuestSpawn(finished.HostSpawn, finished.EntryDirection, guestPos, tb);
                Assert.True(resolved.InBounds);
                guestPos = resolved.Position;
                guestHostPuppet.ResetForRoom(finished.Epoch, finished.HostSpawn);
                guestEnemies.AdvanceEpoch(finished.Epoch);
                FlushBufferedSpawnsForEpoch(finished.Epoch);
                if (guestTrans.CompleteGuestRoomPlacement(finished.Epoch, finished.Target, clock.NowSeconds, out var nextCmd) && nextCmd.HasValue)
                    ExecuteGuestTransition(nextCmd.Value);
            }

            SendPlayerSnap(fromHost: true, ++hostSnapSeq, hostTrans.CurrentEpoch, hostPos, NetVec2.Zero);
            if (guestTrans.Phase == RoomTransitionPhase.Idle)
                SendPlayerSnap(fromHost: false, ++guestSnapSeq, guestTrans.CurrentEpoch, guestPos, NetVec2.Zero);

            wire.Step(dt);
            guestHostPuppet.Step(clock.NowSeconds, (float)dt, BoundsFor(guestTrans.CurrentRoom));
            hostGuestPuppet.Step(clock.NowSeconds, (float)dt, BoundsFor(hostTrans.CurrentRoom));
        }

        // ORACLE 2: Zero Room Ping-Pong & exact room/epoch convergence
        Assert.Equal(hostTrans.CurrentEpoch, guestTrans.CurrentEpoch);
        Assert.Equal(hostTrans.CurrentRoom, guestTrans.CurrentRoom);
        Assert.True(guestTrans.AppliedTransitionCount <= hostTransitionsSent,
            $"Seed {seed}: guest transitions ({guestTrans.AppliedTransitionCount}) exceeded host ({hostTransitionsSent})!");

        // ORACLE 3: Bounded puppet divergence (< 0.15u) after steady convergence
        float errHOnG = NetVec3.Distance2D(guestHostPuppet.CurrentPosition, hostPos);
        float errGOnH = NetVec3.Distance2D(hostGuestPuppet.CurrentPosition, guestPos);
        float maxErr = MathF.Max(errHOnG, errGOnH);
        Assert.True(maxErr < 0.15f, $"Seed {seed} ({profile.Name}): puppet divergence {maxErr:F4}u >= 0.15u (H->G={errHOnG:F4}, G->H={errGOnH:F4})");

        // ORACLE 4: Zero hidden active bosses & all active host bosses bound on guest
        if (hostEnemies.CountActiveBosses() > 0)
        {
            Assert.Equal(hostEnemies.CountActiveBosses(), guestEnemies.CountBoundActiveBosses());
            Assert.Equal(0, guestEnemies.CountHiddenOrphans());
        }

        // ORACLE 5: Exact revive count (never >1 per knockout, never stale HP=0 re-knockout)
        Assert.Equal(revivesIssued, guestRevive.RevivesAppliedCount);
        Assert.Equal(SlotHealthState.Alive, guestRevive.GetSlot(1).State);
        Assert.True(guestRevive.GetSlot(1).CurrentHp > 0f);

        // ORACLE 6: Zero pending / unmatched structure data
        Assert.Equal(0, guestStructs.PendingDataCount);
        Assert.Equal(0, guestStructs.Count);

        return new FuzzerSummary(1, roomTransitions, templeTransitions, bossFights, revivesIssued, structsReconciled, maxErr);
    }

    private static void SendEnemySpawn(VirtualChaosWire wire, int netId, uint epoch, string prefab, NetVec3 pos, bool isBoss)
    {
        var w = new CoreWriter(96);
        w.WriteByte(TagEnemySpawn);
        w.WriteInt(netId);
        w.WriteUInt(epoch);
        w.WriteString(prefab);
        w.WriteVec3(pos);
        w.WriteBool(isBoss);
        wire.Host.Send(VirtualChaosWire.GuestPeerId, w.ToArray(), reliable: true);
    }

    [Fact]
    public void Fuzz500SeededCoopSessionsAcrossAllChaosProfiles()
    {
        using var _ = new MutantScope();

        ChaosProfile[] profiles =
        {
            ChaosProfile.CleanLan,
            ChaosProfile.InternetTypical,
            ChaosProfile.InternetBad,
            ChaosProfile.ExtremeChaos,
            ChaosProfile.MidTransitionStorm,
        };

        int totalRooms = 0;
        int totalTemples = 0;
        int totalBosses = 0;
        int totalRevives = 0;
        int totalStructs = 0;
        float worstPuppetErr = 0f;

        const int totalSessions = 500;
        for (int i = 0; i < totalSessions; i++)
        {
            var profile = profiles[i % profiles.Length];
            var summary = RunSingleSeed(seed: 10000 + i, profile: profile);
            totalRooms += summary.TotalRoomTransitions;
            totalTemples += summary.TotalTempleTransitions;
            totalBosses += summary.TotalBossFights;
            totalRevives += summary.TotalRevives;
            totalStructs += summary.TotalStructuresReconciled;
            if (summary.MaxConvergedPuppetError > worstPuppetErr)
                worstPuppetErr = summary.MaxConvergedPuppetError;
        }

        Assert.True(totalRooms >= 1200, $"Expected >=1200 room transitions across 500 sessions, got {totalRooms}");
        Assert.Equal(500, totalTemples);
        Assert.Equal(totalRooms, totalBosses);
        Assert.Equal(1000, totalRevives);
        Assert.Equal(1000, totalStructs);
        Assert.True(worstPuppetErr < 0.15f, $"Worst converged puppet error {worstPuppetErr:F4}u >= 0.15u");

        _output.WriteLine(
            $"Fuzzed {totalSessions} sessions across {profiles.Length} chaos profiles: " +
            $"rooms={totalRooms}, temples={totalTemples}, bosses={totalBosses}, revives={totalRevives}, " +
            $"structs={totalStructs}, worstConvergedPuppetErr={worstPuppetErr:F4}u");
    }
}
