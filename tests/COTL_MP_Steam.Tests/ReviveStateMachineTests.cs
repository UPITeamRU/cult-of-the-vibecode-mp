using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Tests.Harness;
using Xunit;

namespace COTL_MP_Steam.Tests;

[Collection(SyncMutantsCollection.Name)]
public sealed class ReviveStateMachineTests
{
    internal static void AssertRevivedAppliedExactlyOncePerKnockout()
    {
        var host = new ReviveStateMachine();
        var guest = new ReviveStateMachine();

        Assert.True(host.HostTryKnockOut(slot: 1, currentHp: 0f));
        Assert.True(guest.GuestApplyKnockOut(slot: 1));

        Assert.True(host.HostTryRevive(slot: 1, wakeUpHp: 2f, currentHealthSeq: 50, now: 10.0, out uint gen1));
        Assert.Equal(1u, gen1);

        // Even if Revived(gen=1) is delivered 5x (duplicate/retry), guest applies it EXACTLY ONCE.
        Assert.True(guest.GuestApplyRevive(slot: 1, wakeUpHp: 2f, reviveGen: gen1, healthSeq: 50, now: 10.08));
        for (int i = 0; i < 4; i++)
        {
            Assert.False(guest.GuestApplyRevive(slot: 1, wakeUpHp: 2f, reviveGen: gen1, healthSeq: 50, now: 10.10 + i * 0.05));
        }

        Assert.Equal(1, guest.RevivesAppliedCount);
        Assert.Equal(4, guest.RevivesDedupedCount);
        Assert.Equal(SlotHealthState.Alive, guest.GetSlot(1).State);
        Assert.Equal(2f, guest.GetSlot(1).CurrentHp);
    }

    internal static void AssertRejectsAlivePlayerWakeSpam()
    {
        var host = new ReviveStateMachine();
        // Vanilla WakeAllKnockedOutPlayersWithHealth(2f) fires on alive players after every room clear!
        for (int room = 0; room < 10; room++)
        {
            Assert.False(host.HostTryRevive(slot: 1, wakeUpHp: 2f, currentHealthSeq: (uint)(10 + room), now: room * 5.0, out uint gen));
            Assert.Equal(0u, gen);
        }
        Assert.Equal(10, host.RevivesDedupedCount);
        Assert.Equal(0u, host.GetSlot(1).ReviveGen);
    }

    internal static void AssertStaleZeroHpPacketAfterReviveDoesNotReKnockout()
    {
        var guest = new ReviveStateMachine();
        guest.GuestApplyKnockOut(slot: 1);
        Assert.True(guest.GuestApplyRevive(slot: 1, wakeUpHp: 2f, reviveGen: 1, healthSeq: 105, now: 12.0));

        // Unreliable PlayerHealth(hp=0, seq=100) arrives late AFTER reliable Revived(seq=105) -> MUST be rejected!
        Assert.False(guest.GuestApplyHealthSnapshot(slot: 1, hp: 0f, seq: 100));
        Assert.Equal(2f, guest.GetSlot(1).CurrentHp);
        Assert.Equal(SlotHealthState.Alive, guest.GetSlot(1).State);
        Assert.Equal(1, guest.StaleHealthDroppedCount);

        // Fresh snapshot seq=106 with HP=2 applies cleanly.
        Assert.True(guest.GuestApplyHealthSnapshot(slot: 1, hp: 2f, seq: 106));
        Assert.Equal(2f, guest.GetSlot(1).CurrentHp);
    }

    internal static void AssertGuestRevivesHostUnderLag()
    {
        var clock = new VirtualClock();
        var wire = new VirtualChaosWire(clock, ChaosProfile.InternetBad, seed: 5150);
        var host = new ReviveStateMachine();
        var guest = new ReviveStateMachine();
        uint healthSeq = 20;

        // Wire handlers for KnockedOut (23), ReviveRequest (25), Revived (24)
        wire.Guest.OnMessage += (_, bytes) =>
        {
            var r = new CoreReader(bytes);
            byte id = r.ReadByte();
            if (id == 23)
            {
                byte slot = r.ReadByte();
                guest.GuestApplyKnockOut(slot);
                // Guest immediately sends ReviveRequest(slot)
                var w = new CoreWriter(16);
                w.WriteByte(25);
                w.WriteByte(slot);
                wire.Guest.Send(VirtualChaosWire.HostPeerId, w.ToArray(), reliable: true);
            }
            else if (id == 24)
            {
                byte slot = r.ReadByte();
                float hp = r.ReadFloat();
                uint gen = r.ReadUInt();
                uint seq = r.ReadUInt();
                guest.GuestApplyRevive(slot, hp, gen, seq, clock.NowSeconds);
            }
        };

        wire.Host.OnMessage += (_, bytes) =>
        {
            var r = new CoreReader(bytes);
            if (r.ReadByte() == 25)
            {
                byte slot = r.ReadByte();
                if (host.HostTryRevive(slot, 2f, ++healthSeq, clock.NowSeconds, out uint gen))
                {
                    var w = new CoreWriter(32);
                    w.WriteByte(24);
                    w.WriteByte(slot);
                    w.WriteFloat(2f);
                    w.WriteUInt(gen);
                    w.WriteUInt(healthSeq);
                    wire.Host.Send(VirtualChaosWire.GuestPeerId, w.ToArray(), reliable: true);
                }
            }
        };

        // Host (slot 0) gets knocked out
        Assert.True(host.HostTryKnockOut(slot: 0, currentHp: 0f));
        var koMsg = new CoreWriter(8);
        koMsg.WriteByte(23);
        koMsg.WriteByte(0);
        wire.Host.Send(VirtualChaosWire.GuestPeerId, koMsg.ToArray(), reliable: true);

        wire.DrainUntilQuiet(maxSeconds: 10.0);

        Assert.Equal(SlotHealthState.Alive, host.GetSlot(0).State);
        Assert.Equal(SlotHealthState.Alive, guest.GetSlot(0).State);
        Assert.Equal(2f, host.GetSlot(0).CurrentHp);
        Assert.Equal(2f, guest.GetSlot(0).CurrentHp);
        Assert.Equal(1, guest.RevivesAppliedCount);
    }

    internal static void AssertPartyWipeAndRecovery()
    {
        var guest = new ReviveStateMachine();
        guest.EnterPartyWipe();
        Assert.True(guest.IsPartyWiped);
        Assert.Equal(SlotHealthState.Wiped, guest.GetSlot(0).State);
        Assert.Equal(SlotHealthState.Wiped, guest.GetSlot(1).State);

        guest.ClearPartyWipe(restoredHp: 4f);
        Assert.False(guest.IsPartyWiped);
        Assert.Equal(SlotHealthState.Alive, guest.GetSlot(0).State);
        Assert.Equal(SlotHealthState.Alive, guest.GetSlot(1).State);
        Assert.Equal(4f, guest.GetSlot(1).CurrentHp);
    }

    internal static void AssertHeartDeltaRebaselineNoFeedbackLoop()
    {
        var guest = new ReviveStateMachine();
        guest.GuestApplyKnockOut(slot: 1);
        guest.GuestApplyRevive(slot: 1, wakeUpHp: 2f, reviveGen: 1, healthSeq: 40, now: 20.0);

        // Inside 1.0s rebaseline window: guest MUST NOT echo host's +2 HP revive heal back via PlayerHearts.
        Assert.False(guest.GuestShouldEchoHeartDelta(slot: 1, now: 20.1));
        Assert.False(guest.GuestShouldEchoHeartDelta(slot: 1, now: 20.95));

        // After rebaseline window expires: normal local heart pickup reporting resumes.
        Assert.True(guest.GuestShouldEchoHeartDelta(slot: 1, now: 21.05));
    }

    [Fact]
    public void RevivedAppliedExactlyOncePerKnockout()
    {
        using var _ = new MutantScope();
        AssertRevivedAppliedExactlyOncePerKnockout();
    }

    [Fact]
    public void RejectsAlivePlayerWakeSpam()
    {
        using var _ = new MutantScope();
        AssertRejectsAlivePlayerWakeSpam();
    }

    [Fact]
    public void StaleZeroHpPacketAfterReviveDoesNotReKnockout()
    {
        using var _ = new MutantScope();
        AssertStaleZeroHpPacketAfterReviveDoesNotReKnockout();
    }

    [Fact]
    public void GuestRevivesHostUnderLag()
    {
        using var _ = new MutantScope();
        AssertGuestRevivesHostUnderLag();
    }

    [Fact]
    public void PartyWipeAndRecovery()
    {
        using var _ = new MutantScope();
        AssertPartyWipeAndRecovery();
    }

    [Fact]
    public void HeartDeltaRebaselineNoFeedbackLoop()
    {
        using var _ = new MutantScope();
        AssertHeartDeltaRebaselineNoFeedbackLoop();
    }
}
