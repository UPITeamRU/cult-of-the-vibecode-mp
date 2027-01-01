using System;

namespace COTL_MP_Steam.Core.Sync;

public enum SlotHealthState : byte
{
    Alive = 0,
    KnockedOut = 1,
    Wiped = 2
}

public sealed class SlotReviveRecord
{
    public SlotHealthState State { get; internal set; } = SlotHealthState.Alive;
    public uint ReviveGen { get; internal set; }
    public uint LastHealthSeq { get; internal set; }
    public uint MinValidHealthSeq { get; internal set; }
    public double LastReviveAt { get; internal set; } = -100.0;
    public double RebaselineUntil { get; internal set; }
    public float CurrentHp { get; internal set; } = 6f;
    public bool HasHealthSeq { get; internal set; }
}

/// <summary>
/// Per-slot knockout/revive/wipe finite state machine with monotonic revive generation,
/// stale-zero-HP snapshot rejection, and anti-echo heart baseline guard.
/// </summary>
public sealed class ReviveStateMachine
{
    public const double DefaultRebaselineSeconds = 1.0;

    private readonly SlotReviveRecord[] _slots;

    public bool IsPartyWiped { get; private set; }
    public int RevivesAppliedCount { get; private set; }
    public int RevivesDedupedCount { get; private set; }
    public int StaleHealthDroppedCount { get; private set; }

    public ReviveStateMachine(int slotCount = 2)
    {
        if (slotCount < 1) slotCount = 2;
        _slots = new SlotReviveRecord[slotCount];
        for (int i = 0; i < slotCount; i++)
            _slots[i] = new SlotReviveRecord();
    }

    public SlotReviveRecord GetSlot(int slot)
    {
        if (slot < 0 || slot >= _slots.Length)
            throw new ArgumentOutOfRangeException(nameof(slot));
        return _slots[slot];
    }

    public void Reset()
    {
        IsPartyWiped = false;
        RevivesAppliedCount = 0;
        RevivesDedupedCount = 0;
        StaleHealthDroppedCount = 0;
        for (int i = 0; i < _slots.Length; i++)
            _slots[i] = new SlotReviveRecord();
    }

    public bool HostTryKnockOut(int slot, float currentHp = 0f)
    {
        if (slot < 0 || slot >= _slots.Length) return false;
        SlotReviveRecord rec = _slots[slot];
        if (!SyncMutants.DisableReviveGenerationGuard && rec.State == SlotHealthState.KnockedOut)
            return false;

        rec.State = SlotHealthState.KnockedOut;
        rec.CurrentHp = System.Math.Max(0f, currentHp);
        return true;
    }

    /// <summary>
    /// Host side: validates that the slot was genuinely knocked out before incrementing reviveGen
    /// and authorizing a Revived broadcast (prevents WakeAllKnockedOutPlayersWithHealth spam!).
    /// </summary>
    public bool HostTryRevive(int slot, float wakeUpHp, uint currentHealthSeq, double now, out uint reviveGen)
    {
        reviveGen = 0;
        if (slot < 0 || slot >= _slots.Length) return false;
        SlotReviveRecord rec = _slots[slot];

        if (!SyncMutants.DisableReviveGenerationGuard)
        {
            if (rec.State != SlotHealthState.KnockedOut && rec.State != SlotHealthState.Wiped)
            {
                RevivesDedupedCount++;
                return false;
            }
        }

        rec.ReviveGen++;
        rec.State = SlotHealthState.Alive;
        rec.CurrentHp = wakeUpHp;
        rec.MinValidHealthSeq = currentHealthSeq;
        rec.LastReviveAt = now;
        IsPartyWiped = false;
        reviveGen = rec.ReviveGen;
        return true;
    }

    public bool GuestApplyKnockOut(int slot)
    {
        if (slot < 0 || slot >= _slots.Length) return false;
        SlotReviveRecord rec = _slots[slot];
        if (!SyncMutants.DisableReviveGenerationGuard && rec.State == SlotHealthState.KnockedOut)
            return false;

        rec.State = SlotHealthState.KnockedOut;
        rec.CurrentHp = 0f;
        return true;
    }

    /// <summary>
    /// Guest side: applies an authoritative Revived packet exactly once per reviveGen.
    /// Rejects duplicate or out-of-order revive packets and sets the anti-echo heart baseline guard.
    /// </summary>
    public bool GuestApplyRevive(int slot, float wakeUpHp, uint reviveGen, uint healthSeq, double now)
    {
        if (slot < 0 || slot >= _slots.Length) return false;
        SlotReviveRecord rec = _slots[slot];

        if (!SyncMutants.DisableReviveGenerationGuard)
        {
            if (reviveGen <= rec.ReviveGen)
            {
                RevivesDedupedCount++;
                return false;
            }
        }

        rec.ReviveGen = reviveGen;
        rec.State = SlotHealthState.Alive;
        rec.CurrentHp = wakeUpHp;
        rec.MinValidHealthSeq = healthSeq;
        rec.LastHealthSeq = healthSeq;
        rec.HasHealthSeq = true;
        rec.LastReviveAt = now;
        rec.RebaselineUntil = now + DefaultRebaselineSeconds;
        IsPartyWiped = false;
        RevivesAppliedCount++;
        return true;
    }

    /// <summary>
    /// Guest side: validates and applies an unreliable PlayerHealth snapshot.
    /// Drops out-of-order snapshots and rejects stale HP &lt;= 0 snapshots older than the last revive.
    /// </summary>
    public bool GuestApplyHealthSnapshot(int slot, float hp, uint seq)
    {
        if (slot < 0 || slot >= _slots.Length) return false;
        SlotReviveRecord rec = _slots[slot];

        if (!SyncMutants.DisableReviveGenerationGuard)
        {
            if (rec.HasHealthSeq && !SnapshotSmoother.IsNewerSeq(seq, rec.LastHealthSeq))
            {
                StaleHealthDroppedCount++;
                return false;
            }
            if (hp <= 0f && rec.State == SlotHealthState.Alive && rec.ReviveGen > 0 &&
                !SnapshotSmoother.IsNewerSeq(seq, rec.MinValidHealthSeq))
            {
                StaleHealthDroppedCount++;
                return false;
            }
        }

        rec.LastHealthSeq = seq;
        rec.HasHealthSeq = true;
        rec.CurrentHp = hp;
        return true;
    }

    /// <summary>
    /// Returns false while the guest is within the post-revive rebaseline window so host-granted
    /// revive HP is never echoed back via PlayerHearts.
    /// </summary>
    public bool GuestShouldEchoHeartDelta(int slot, double now)
    {
        if (slot < 0 || slot >= _slots.Length) return false;
        if (SyncMutants.DisableReviveGenerationGuard)
            return true;
        return now >= _slots[slot].RebaselineUntil;
    }

    public void EnterPartyWipe()
    {
        IsPartyWiped = true;
        for (int i = 0; i < _slots.Length; i++)
        {
            _slots[i].State = SlotHealthState.Wiped;
            _slots[i].CurrentHp = 0f;
        }
    }

    public void ClearPartyWipe(float restoredHp = 2f)
    {
        IsPartyWiped = false;
        for (int i = 0; i < _slots.Length; i++)
        {
            if (_slots[i].State == SlotHealthState.Wiped)
            {
                _slots[i].State = SlotHealthState.Alive;
                if (_slots[i].CurrentHp <= 0f)
                    _slots[i].CurrentHp = restoredHp;
            }
        }
    }
}
