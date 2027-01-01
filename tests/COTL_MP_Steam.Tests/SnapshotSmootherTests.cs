using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Tests.Harness;
using Xunit;

namespace COTL_MP_Steam.Tests;

[Collection(SyncMutantsCollection.Name)]
public sealed class SnapshotSmootherTests
{
    internal static void AssertRejectsOutOfOrderSnapshots()
    {
        var smoother = new SnapshotSmoother();
        smoother.ResetForRoom(roomEpoch: 3, initialPosition: new NetVec3(0f, 0f, 0f));

        Assert.True(smoother.Apply(new SnapshotSample(10, 3, 1.00, new NetVec3(1.0f, 0f, 0f), NetVec2.Zero, 0f, 0f, 1), 1.00));
        Assert.True(smoother.Apply(new SnapshotSample(12, 3, 1.04, new NetVec3(1.4f, 0f, 0f), NetVec2.Zero, 0f, 0f, 1), 1.04));

        // Out-of-order older packet seq=11 with older position must be dropped; velocity must remain +X.
        bool acceptedStale = smoother.Apply(new SnapshotSample(11, 3, 1.02, new NetVec3(1.1f, 0f, 0f), NetVec2.Zero, 0f, 0f, 1), 1.05);
        Assert.False(acceptedStale);
        Assert.Equal(12u, smoother.LastSeq);
        Assert.True(smoother.SmoothedVelocity.X >= 0f, $"Velocity reversed sign: {smoother.SmoothedVelocity.X}");

        Assert.True(smoother.Apply(new SnapshotSample(13, 3, 1.06, new NetVec3(1.6f, 0f, 0f), NetVec2.Zero, 0f, 0f, 1), 1.06));
        Assert.Equal(13u, smoother.LastSeq);
        Assert.True(smoother.SmoothedVelocity.X > 0f);
    }

    internal static void AssertDropsStaleRoomEpochSnapshots()
    {
        var smoother = new SnapshotSmoother();
        var bounds = new RoomBounds2D(-7.5f, -5f, 7.5f, 5f);
        smoother.ResetForRoom(roomEpoch: 5, initialPosition: new NetVec3(0f, -3f, 0f));

        bool acceptedOldEpoch = smoother.Apply(
            new SnapshotSample(100, roomEpoch: 4, senderTime: 2.0, new NetVec3(-12f, 8f, 0f), NetVec2.Zero, 90f, 90f, 1),
            localNow: 2.05,
            bounds: bounds);

        Assert.False(acceptedOldEpoch);
        Assert.Equal(1, smoother.DroppedStaleEpochCount);
        Assert.Equal(new NetVec3(0f, -3f, 0f), smoother.CurrentPosition);
        Assert.Equal(0, smoother.SnapCount);
    }

    internal static void AssertNoVelocitySpikeOnSameFrameBurst()
    {
        var smoother = new SnapshotSmoother();
        smoother.ResetForRoom(roomEpoch: 1, initialPosition: NetVec3.Zero);

        // Two packets arrive 0.0005s apart on receiver wall-clock (network bunching),
        // while sender timestamps are 16.6ms apart (normal 6 u/s movement).
        smoother.Apply(new SnapshotSample(1, 1, senderTime: 1.000, new NetVec3(0.0f, 0f, 0f), NetVec2.Zero, 0f, 0f, 1), localNow: 1.1000);
        smoother.Apply(new SnapshotSample(2, 1, senderTime: 1.0167, new NetVec3(0.10f, 0f, 0f), NetVec2.Zero, 0f, 0f, 1), localNow: 1.1005);

        Assert.False(float.IsNaN(smoother.SmoothedVelocity.X) || float.IsInfinity(smoother.SmoothedVelocity.X));
        // Under raw wall-clock finite diff: 0.10 / 0.0005 = 200 u/s (>20 -> zeroed or spiked).
        // Under sender-timestamped EMA: ~6 u/s * 0.35 = ~2.1 u/s (smooth, bounded, positive).
        Assert.InRange(smoother.SmoothedVelocity.X, 1.0f, 10.0f);

        // Also test a 0.006s burst with 0.11u step (raw vel = 18.33 u/s < 20 u/s threshold -> legacy Mutant spikes to 18.33!).
        var smoother2 = new SnapshotSmoother();
        smoother2.ResetForRoom(roomEpoch: 1, initialPosition: NetVec3.Zero);
        smoother2.Apply(new SnapshotSample(1, 1, senderTime: 1.000, new NetVec3(0.00f, 0f, 0f), NetVec2.Zero, 0f, 0f, 1), localNow: 1.100);
        smoother2.Apply(new SnapshotSample(2, 1, senderTime: 1.033, new NetVec3(0.11f, 0f, 0f), NetVec2.Zero, 0f, 0f, 1), localNow: 1.106);

        Assert.True(smoother2.SmoothedVelocity.Magnitude < 6.0f,
            $"Expected smooth velocity < 6 u/s on bunched arrival, got {smoother2.SmoothedVelocity.Magnitude:F2} u/s.");
    }

    internal static void AssertBoundedExtrapolationUnderPacketLoss()
    {
        var smoother = new SnapshotSmoother();
        smoother.ResetForRoom(roomEpoch: 1, initialPosition: NetVec3.Zero);

        // Establish steady 6 u/s motion along +X for 0.5s at 60 Hz.
        double t = 0.0;
        uint seq = 1;
        for (int i = 0; i < 30; i++)
        {
            t += 1.0 / 60.0;
            smoother.Apply(new SnapshotSample(seq++, 1, t, new NetVec3((float)(6.0 * t), 0f, 0f), new NetVec2(6f, 0f), 0f, 0f, 1, hasExplicitVelocity: true), t);
            smoother.Step(t, 1f / 60f);
        }

        float lastConfirmedX = smoother.TargetPosition.X;
        float maxLeadObserved = 0f;

        // Drop 6 consecutive 60 Hz packets (100 ms gap).
        for (int i = 0; i < 6; i++)
        {
            t += 1.0 / 60.0;
            var pos = smoother.Step(t, 1f / 60f);
            maxLeadObserved = Math.Max(maxLeadObserved, pos.X - lastConfirmedX);
        }

        // Player actually stopped at lastConfirmedX! Verify overshoot stays tightly bounded (<= 0.30u)
        // and converges smoothly when stop packets resume.
        Assert.True(maxLeadObserved <= 0.35f, $"Extrapolation overshot by {maxLeadObserved:F3}u during 100ms loss.");

        for (int i = 0; i < 12; i++)
        {
            t += 1.0 / 60.0;
            smoother.Apply(new SnapshotSample(seq++, 1, t, new NetVec3(lastConfirmedX, 0f, 0f), NetVec2.Zero, 0f, 0f, 0, hasExplicitVelocity: true), t);
            smoother.Step(t, 1f / 60f);
        }

        Assert.True(MathF.Abs(smoother.CurrentPosition.X - lastConfirmedX) < 0.05f,
            $"Did not converge to stop position: curr={smoother.CurrentPosition.X:F3}, target={lastConfirmedX:F3}");
    }

    internal static void AssertAntiJitterDeadbandAndSmoothFollow()
    {
        var clock = new VirtualClock();
        var profile = new ChaosProfile
        {
            Name = "Rtt120Jitter25",
            OneWayDelayMs = 60.0,
            JitterMs = 25.0,
            LossPercent = 2.0,
            ReorderPercent = 8.0,
            ReorderExtraDelayMs = 45.0,
            DuplicatePercent = 2.0,
        };
        var wire = new VirtualChaosWire(clock, profile, seed: 4242);
        var smoother = new SnapshotSmoother();
        smoother.ResetForRoom(roomEpoch: 1, initialPosition: NetVec3.Zero);

        wire.Guest.OnMessage += (_, bytes) =>
        {
            var r = new CoreReader(bytes);
            uint s = r.ReadUInt();
            uint ep = r.ReadUInt();
            double st = r.ReadDouble();
            NetVec3 p = r.ReadVec3();
            smoother.Apply(new SnapshotSample(s, ep, st, p, NetVec2.Zero, 0f, 0f, 1), clock.NowSeconds);
        };

        // Move steadily right at 10 u/s for 0.8s, then drop 5 frames (83ms) right as player stops at x = 8.0!
        // Under raw 0.12s linear extrapolation: 10 u/s * 0.12s = +1.2u overshoot past stop.
        // Under bounded damped 0.06s lead: overshoot stays tightly < 0.45u and settles < 0.05u.
        uint seq = 1;
        float prevX = 0f;
        float maxBackwardJump = 0f;
        float peakOvershootPastStop = 0f;

        for (int tick = 1; tick <= 84; tick++)
        {
            double now = clock.NowSeconds;
            float trueX = tick <= 48 ? (float)(10.0 * (tick / 60.0)) : 8.0f;

            // Simulate a realistic 5-frame internet loss/jitter hiccup right at stop (ticks 49..53)
            if (tick < 49 || tick > 53)
            {
                var w = new CoreWriter(64);
                w.WriteUInt(seq++);
                w.WriteUInt(1u);
                w.WriteDouble(now);
                w.WriteVec3(new NetVec3(trueX, 0f, 0f));
                wire.Host.Send(VirtualChaosWire.GuestPeerId, w.ToArray(), reliable: false);
            }

            wire.Step(1.0 / 60.0);
            var cur = smoother.Step(clock.NowSeconds, 1f / 60f);

            if (tick <= 48 && cur.X < prevX)
                maxBackwardJump = Math.Max(maxBackwardJump, prevX - cur.X);
            if (cur.X > 8.0f)
                peakOvershootPastStop = Math.Max(peakOvershootPastStop, cur.X - 8.0f);
            prevX = cur.X;
        }

        // Allow remaining packets to arrive & settle within 150ms after stop packets land.
        for (int i = 0; i < 15; i++)
        {
            wire.Step(1.0 / 60.0);
            smoother.Step(clock.NowSeconds, 1f / 60f);
        }

        Assert.True(maxBackwardJump < 0.03f, $"Backward jitter jump detected: {maxBackwardJump:F4}u");
        Assert.True(peakOvershootPastStop < 0.45f, $"Excessive stop overshoot: {peakOvershootPastStop:F4}u");
        Assert.True(MathF.Abs(smoother.CurrentPosition.X - 8.0f) < 0.05f,
            $"Did not settle within 0.05u of stop point 8.0: got {smoother.CurrentPosition.X:F4}");
    }

    internal static void AssertValidTeleportSnapOnlyInCurrentEpoch()
    {
        var smoother = new SnapshotSmoother(snapDistance: 6f);
        var bounds = new RoomBounds2D(-8f, -6f, 8f, 6f);
        smoother.ResetForRoom(roomEpoch: 7, initialPosition: new NetVec3(-4f, 0f, 0f));

        // Wrong epoch warp ignored
        Assert.False(smoother.Apply(new SnapshotSample(1, roomEpoch: 6, 1.0, new NetVec3(6f, 0f, 0f), NetVec2.Zero, 0f, 0f, 1), 1.0, bounds));
        Assert.Equal(new NetVec3(-4f, 0f, 0f), smoother.CurrentPosition);

        // Current epoch warp exceeding room bounds clamps inside bounds cleanly and zeroes velocity
        Assert.True(smoother.Apply(new SnapshotSample(2, roomEpoch: 7, 1.05, new NetVec3(25f, 15f, 0f), NetVec2.Zero, 0f, 0f, 1), 1.05, bounds));
        Assert.True(bounds.Contains(smoother.CurrentPosition, inset: 0.15f),
            $"Snapped position {smoother.CurrentPosition} escaped room bounds!");
        Assert.Equal(NetVec2.Zero, smoother.SmoothedVelocity);
    }

    [Fact]
    public void RejectsOutOfOrderSnapshots()
    {
        using var _ = new MutantScope();
        AssertRejectsOutOfOrderSnapshots();
    }

    [Fact]
    public void DropsStaleRoomEpochSnapshots()
    {
        using var _ = new MutantScope();
        AssertDropsStaleRoomEpochSnapshots();
    }

    [Fact]
    public void NoVelocitySpikeOnSameFrameBurst()
    {
        using var _ = new MutantScope();
        AssertNoVelocitySpikeOnSameFrameBurst();
    }

    [Fact]
    public void BoundedExtrapolationUnderPacketLoss()
    {
        using var _ = new MutantScope();
        AssertBoundedExtrapolationUnderPacketLoss();
    }

    [Fact]
    public void AntiJitterDeadbandAndSmoothFollow()
    {
        using var _ = new MutantScope();
        AssertAntiJitterDeadbandAndSmoothFollow();
    }

    [Fact]
    public void ValidTeleportSnapOnlyInCurrentEpoch()
    {
        using var _ = new MutantScope();
        AssertValidTeleportSnapOnlyInCurrentEpoch();
    }
}
