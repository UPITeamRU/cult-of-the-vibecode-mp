using System.Buffers.Binary;
using COTL_MP_Steam.Tests.Harness;
using Xunit;

namespace COTL_MP_Steam.Tests;

[Collection(SyncMutantsCollection.Name)]
public sealed class ChaosWireTests
{
    private static byte[] MakeSeqPacket(byte msgId, int seq, int extraBytes = 0)
    {
        byte[] buf = new byte[5 + extraBytes];
        buf[0] = msgId;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(1, 4), seq);
        return buf;
    }

    private static (byte msgId, int seq) ParseSeqPacket(byte[] buf) =>
        (buf[0], BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(1, 4)));

    [Fact]
    public void CleanLan_DeliversInOrderWithinExpectedRtt()
    {
        var clock = new VirtualClock();
        var wire = new VirtualChaosWire(clock, ChaosProfile.CleanLan, seed: 42);
        var received = new List<(int seq, double atMs)>();
        wire.Guest.OnMessage += (_, data) =>
        {
            var (_, seq) = ParseSeqPacket(data);
            received.Add((seq, clock.NowMs));
        };

        for (int i = 1; i <= 20; i++)
        {
            wire.Host.Send(VirtualChaosWire.GuestPeerId, MakeSeqPacket(20, i), reliable: true);
            wire.Step(1.0 / 60.0);
        }
        wire.DrainUntilQuiet();

        Assert.Equal(20, received.Count);
        Assert.Equal(Enumerable.Range(1, 20), received.Select(r => r.seq));
        Assert.Equal(0, wire.Stats.DroppedUnreliable);
        Assert.Equal(0, wire.Stats.ReliableRetransmits);
    }

    [Fact]
    public void DeterministicSeed_ProducesBitIdenticalDeliveryTrace()
    {
        static List<(double t, int seq)> Run(int seed)
        {
            var clock = new VirtualClock();
            var wire = new VirtualChaosWire(clock, ChaosProfile.InternetBad, seed);
            var trace = new List<(double t, int seq)>();
            wire.Guest.OnMessage += (_, data) =>
            {
                var (_, seq) = ParseSeqPacket(data);
                trace.Add((Math.Round(clock.NowSeconds, 6), seq));
            };
            for (int i = 1; i <= 120; i++)
            {
                wire.Host.Send(VirtualChaosWire.GuestPeerId, MakeSeqPacket(20, i), reliable: i % 10 == 0);
                wire.Step(1.0 / 60.0);
            }
            wire.DrainUntilQuiet();
            return trace;
        }

        var runA = Run(9001);
        var runB = Run(9001);
        var runC = Run(9002);

        Assert.Equal(runA, runB);
        Assert.NotEmpty(runA);
        Assert.NotEqual(runA, runC);
    }

    [Fact]
    public void Unreliable_UnderInternetBad_ExhibitsLossReorderingAndDuplication()
    {
        var clock = new VirtualClock();
        var wire = new VirtualChaosWire(clock, ChaosProfile.InternetBad, seed: 2027);
        var seqs = new List<int>();
        wire.Guest.OnMessage += (_, data) => seqs.Add(ParseSeqPacket(data).seq);

        for (int i = 1; i <= 400; i++)
        {
            wire.Host.Send(VirtualChaosWire.GuestPeerId, MakeSeqPacket(20, i), reliable: false);
            wire.Step(1.0 / 60.0);
        }
        wire.DrainUntilQuiet();

        Assert.True(wire.Stats.DroppedUnreliable > 0, "Expected unreliable packet drops under InternetBad.");
        Assert.True(wire.Stats.ReorderedPackets > 0, "Expected reordered packets under InternetBad.");
        Assert.True(wire.Stats.DuplicatedPackets > 0, "Expected duplicated packets under InternetBad.");

        bool observedOutOfOrder = false;
        for (int i = 1; i < seqs.Count; i++)
        {
            if (seqs[i] < seqs[i - 1])
            {
                observedOutOfOrder = true;
                break;
            }
        }
        Assert.True(observedOutOfOrder, "Expected observable out-of-order delivery on unreliable stream.");
    }

    [Fact]
    public void Reliable_UnderExtremeChaos_DeliversAllMessagesInStrictOrderWithoutDuplicates()
    {
        var clock = new VirtualClock();
        var wire = new VirtualChaosWire(clock, ChaosProfile.ExtremeChaos, seed: 777);
        var received = new List<int>();
        wire.Guest.OnMessage += (_, data) => received.Add(ParseSeqPacket(data).seq);

        const int count = 150;
        for (int i = 1; i <= count; i++)
        {
            wire.Host.Send(VirtualChaosWire.GuestPeerId, MakeSeqPacket(42, i), reliable: true, bulk: false);
            wire.Step(1.0 / 60.0);
        }
        wire.DrainUntilQuiet(maxSeconds: 20.0);

        Assert.True(wire.Stats.ReliableRetransmits > 0, "Expected simulated reliable retransmits under ExtremeChaos.");
        Assert.Equal(Enumerable.Range(1, count), received);
    }

    [Fact]
    public void BulkLaneIsolation_ReliableLossOnLane1DoesNotHeadOfLineBlockLane0()
    {
        var clock = new VirtualClock();
        var profile = new ChaosProfile
        {
            Name = "LossySlowLink",
            OneWayDelayMs = 80.0,
            JitterMs = 5.0,
            LossPercent = 30.0,
            RateLimitKBPerSec = 0,
        };
        var wire = new VirtualChaosWire(clock, profile, seed: 12345);
        var bulkArrivals = new List<(int seq, double t)>();
        var gameplayArrivals = new List<(int seq, double t)>();

        wire.Guest.OnMessage += (_, data) =>
        {
            var (msgId, seq) = ParseSeqPacket(data);
            if (msgId == 11) bulkArrivals.Add((seq, clock.NowSeconds));
            else if (msgId == 42) gameplayArrivals.Add((seq, clock.NowSeconds));
        };

        // Send a burst of SaveChunk (11) on BulkLane and RoomChange (42) on GameplayLane concurrently.
        for (int i = 1; i <= 20; i++)
        {
            wire.Host.Send(VirtualChaosWire.GuestPeerId, MakeSeqPacket(11, i, extraBytes: 1024), reliable: true, bulk: true);
            wire.Host.Send(VirtualChaosWire.GuestPeerId, MakeSeqPacket(42, i), reliable: true, bulk: false);
        }
        wire.DrainUntilQuiet(maxSeconds: 15.0);

        Assert.Equal(Enumerable.Range(1, 20), bulkArrivals.Select(x => x.seq));
        Assert.Equal(Enumerable.Range(1, 20), gameplayArrivals.Select(x => x.seq));
        // Because lanes are independent, arrival times are decoupled (not strictly interleaved behind Lane 1 HOL stalls).
        Assert.Contains(gameplayArrivals, g => bulkArrivals.Any(b => b.seq == g.seq && Math.Abs(b.t - g.t) > 0.05));
    }

    [Fact]
    public void ReceiveDrainBudget_CapAt32StallsBurstsWhileFullDrainClearsSingleTick()
    {
        static int DrainSingleTick(bool capAt32)
        {
            var clock = new VirtualClock();
            var wire = new VirtualChaosWire(clock, ChaosProfile.CleanLan with { OneWayDelayMs = 10.0, JitterMs = 0.0 }, seed: 1);
            wire.Guest.MaxMessagesPerPump = capAt32 ? 32 : 512;
            int received = 0;
            wire.Guest.OnMessage += (_, _) => received++;

            var burst = Enumerable.Range(1, 96).Select(i => MakeSeqPacket(20, i));
            wire.InjectBurst(fromHost: true, burst, reliable: false);
            clock.AdvanceMs(20.0);
            wire.Guest.Pump();
            return received;
        }

        // Mutation twin demonstration: legacy SteamTransport cap (32) leaves 64 packets stuck across frames.
        Assert.Equal(32, DrainSingleTick(capAt32: true));
        Assert.Equal(96, DrainSingleTick(capAt32: false));
    }

    [Fact]
    public void MidTransitionStorm_InjectsStaleUnreliablePacketsAcrossReliableBarrier()
    {
        var clock = new VirtualClock();
        var wire = new VirtualChaosWire(clock, ChaosProfile.MidTransitionStorm, seed: 31415);
        var events = new List<(byte msgId, int seq)>();
        wire.Guest.OnMessage += (_, data) => events.Add(ParseSeqPacket(data));

        // 15 unreliable epoch-1 snapshots delayed by 120ms so they land AFTER reliable RoomChange(epoch=2).
        var stale = Enumerable.Range(1, 15).Select(i => MakeSeqPacket(20, i));
        wire.InjectBurst(fromHost: true, stale, reliable: false, extraDelayMs: 180.0);
        wire.Host.Send(VirtualChaosWire.GuestPeerId, MakeSeqPacket(42, 2), reliable: true);
        wire.DrainUntilQuiet(maxSeconds: 10.0);

        int roomChangeIdx = events.FindIndex(e => e.msgId == 42 && e.seq == 2);
        Assert.True(roomChangeIdx >= 0, "Reliable RoomChange must arrive.");
        Assert.Contains(events.Skip(roomChangeIdx + 1), e => e.msgId == 20);
    }

    [Fact]
    public void BandwidthCap_AppliesBackpressureAndReportsPendingReliableBytes()
    {
        var clock = new VirtualClock();
        var wire = new VirtualChaosWire(clock, ChaosProfile.ExtremeChaos with { RateLimitKBPerSec = 128 }, seed: 55);

        // Send 256 KB on a 128 KB/s link -> should take ~2 seconds and report pending bytes immediately.
        for (int i = 1; i <= 4; i++)
        {
            wire.Host.Send(VirtualChaosWire.GuestPeerId, MakeSeqPacket(11, i, extraBytes: 65536), reliable: true, bulk: true);
        }

        Assert.True(wire.Host.PendingReliableBytes(VirtualChaosWire.BulkLane) >= 262144);
        wire.DrainUntilQuiet(maxSeconds: 10.0);
        Assert.Equal(0, wire.Host.PendingReliableBytes());
        Assert.True(clock.NowSeconds >= 1.9, $"Expected >=1.9s pacing at 128 KB/s, got {clock.NowSeconds:F3}s.");
    }

    [Fact]
    public void Partition_HoldsReliableAndRecoversAfterHeal()
    {
        var clock = new VirtualClock();
        var wire = new VirtualChaosWire(clock, ChaosProfile.CleanLan, seed: 88);
        var received = new List<(byte msgId, int seq)>();
        wire.Guest.OnMessage += (_, data) => received.Add(ParseSeqPacket(data));

        wire.SimulatePartition(durationSeconds: 1.5);
        wire.Host.Send(VirtualChaosWire.GuestPeerId, MakeSeqPacket(20, 1), reliable: false);
        wire.Host.Send(VirtualChaosWire.GuestPeerId, MakeSeqPacket(42, 99), reliable: true);

        // During partition nothing arrives.
        for (int i = 0; i < 60; i++) wire.Step(1.0 / 60.0);
        Assert.Empty(received);

        // After partition heals, reliable packet delivers while dropped unreliable stays lost.
        wire.DrainUntilQuiet(maxSeconds: 5.0);
        Assert.Single(received);
        Assert.Equal(((byte)42, 99), received[0]);
    }
}
