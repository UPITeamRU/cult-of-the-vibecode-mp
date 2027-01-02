using System;
using System.Collections.Generic;
using COTL_MP_Steam.Core.Math;

namespace COTL_MP_Steam.Core.Sync;

public enum RoomTransitionPhase : byte
{
    Idle = 0,
    Transitioning = 1,
    AwaitingPlacement = 2
}

public readonly struct RoomChangeCommand
{
    public readonly uint Epoch;
    public readonly RoomCoord Target;
    public readonly EntryDirection EntryDirection;
    public readonly NetVec3 HostSpawn;
    public readonly NetVec3 GuestSpawn;
    public readonly RoomCoord Previous;
    public readonly bool Teleport;
    public readonly bool HasHostSpawn;

    public RoomChangeCommand(
        uint epoch,
        RoomCoord target,
        EntryDirection entryDirection,
        NetVec3 hostSpawn,
        NetVec3 guestSpawn,
        RoomCoord previous = default,
        bool teleport = false,
        bool hasHostSpawn = false)
    {
        Previous = previous;
        Teleport = teleport;
        HasHostSpawn = hasHostSpawn;
        Epoch = epoch;
        Target = target;
        EntryDirection = entryDirection;
        HostSpawn = hostSpawn;
        GuestSpawn = guestSpawn;
    }
}

public enum DoorMatchMode : byte
{
    None = 0,
    ExactRadius = 1,
    DestinationFallback = 2,
    BiomeBaseManagerFallback = 3
}

public readonly struct DoorCandidate
{
    public readonly int Destination;
    public readonly NetVec3 Position;
    public readonly bool Active;
    public readonly int Index;

    public DoorCandidate(int destination, NetVec3 position, bool active, int index)
    {
        Destination = destination;
        Position = position;
        Active = active;
        Index = index;
    }
}

public readonly struct DoorMatchResult
{
    public readonly DoorMatchMode Mode;
    public readonly int MatchedIndex;
    public readonly float Distance;

    public bool Found => Mode != DoorMatchMode.None;

    public DoorMatchResult(DoorMatchMode mode, int matchedIndex, float distance)
    {
        Mode = mode;
        MatchedIndex = matchedIndex;
        Distance = distance;
    }
}

/// <summary>
/// Monotonic room-epoch transition state machine that coalesces rapid mid-transition
/// RoomChange commands (eliminating 0,2 <-> 0,1 ping-pong), enforces post-entry door immunity,
/// gates cross-room snapshots, and provides resilient Church/Base door fallback resolution.
/// </summary>
public sealed class RoomTransitionStateMachine
{
    public const double DefaultDoorImmunitySeconds = 0.85;
    public const double DefaultGuestRequestDebounceSeconds = 1.0;

    public double DoorImmunitySeconds { get; set; } = DefaultDoorImmunitySeconds;
    public double GuestRequestDebounceSeconds { get; set; } = DefaultGuestRequestDebounceSeconds;

    public uint CurrentEpoch { get; private set; } = 1;
    public uint PendingEpoch { get; private set; }
    public uint LastAckedEpoch { get; private set; }
    public RoomCoord CurrentRoom { get; private set; }
    public RoomTransitionPhase Phase { get; private set; } = RoomTransitionPhase.Idle;
    public double DoorImmunityUntil { get; private set; }
    public double LastGuestRequestAt { get; private set; } = -100.0;
    public RoomChangeCommand? ActiveCommand { get; private set; }
    public RoomChangeCommand? CoalescedCommand { get; private set; }

    public int AppliedTransitionCount { get; private set; }
    public int CoalescedTransitionCount { get; private set; }
    public int DroppedStaleCount { get; private set; }

    public bool IsDoorImmune(double now) => !SyncMutants.DisableRoomTransitionEpoch && now < DoorImmunityUntil;

    public void Reset(RoomCoord initialRoom = default, uint initialEpoch = 1)
    {
        CurrentEpoch = initialEpoch == 0 ? 1u : initialEpoch;
        PendingEpoch = 0;
        LastAckedEpoch = 0;
        CurrentRoom = initialRoom;
        Phase = RoomTransitionPhase.Idle;
        DoorImmunityUntil = 0.0;
        LastGuestRequestAt = -100.0;
        ActiveCommand = null;
        CoalescedCommand = null;
        AppliedTransitionCount = 0;
        CoalescedTransitionCount = 0;
        DroppedStaleCount = 0;
    }

    /// <summary>
    /// Host side: creates a new monotonic RoomChangeCommand when the host enters a new room.
    /// Returns null if suppressed by duplicate coordinate or active post-entry door immunity.
    /// </summary>
    public RoomChangeCommand? BeginHostRoomChange(
        RoomCoord target,
        EntryDirection entryDirection,
        NetVec3 hostSpawn,
        NetVec3 guestSpawn,
        double now,
        bool force = false)
    {
        if (!SyncMutants.DisableRoomTransitionEpoch)
        {
            if (!force && target == CurrentRoom && AppliedTransitionCount > 0)
            {
                return null;
            }
            if (!force && IsDoorImmune(now))
            {
                return null;
            }
            CurrentEpoch++;
            DoorImmunityUntil = now + DoorImmunitySeconds;
        }
        else
        {
            CurrentEpoch++;
        }

        CurrentRoom = target;
        Phase = RoomTransitionPhase.Idle;
        AppliedTransitionCount++;
        var cmd = new RoomChangeCommand(CurrentEpoch, target, entryDirection, hostSpawn, guestSpawn);
        ActiveCommand = cmd;
        return cmd;
    }

    public bool CanAcceptGuestDoorRequest(double now, bool combatLocked, bool transitionActive)
    {
        if (combatLocked || transitionActive)
            return false;
        if (!SyncMutants.DisableRoomTransitionEpoch)
        {
            if (IsDoorImmune(now))
                return false;
            if (now - LastGuestRequestAt < GuestRequestDebounceSeconds)
                return false;
        }
        LastGuestRequestAt = now;
        return true;
    }

    public void OnGuestRoomAck(uint epoch)
    {
        if (epoch > LastAckedEpoch)
            LastAckedEpoch = epoch;
    }

    /// <summary>
    /// Guest side: handles an incoming RoomChangeCommand from the host.
    /// Returns true if the caller should immediately begin a transition to <paramref name="toExecute"/>.
    /// If a transition is already underway, newer commands are coalesced and returned upon completion
    /// of the current fade (preventing MMTransition.StopCurrentTransition ping-pong).
    /// </summary>
    public bool OnHostRoomChange(RoomChangeCommand cmd, double now, out RoomChangeCommand toExecute)
    {
        toExecute = default;

        if (SyncMutants.DisableRoomTransitionEpoch)
        {
            // Mutant: reproduces legacy v0.1.0 raw (x,y) comparison with no epoch or coalescing.
            if (cmd.Target == CurrentRoom && Phase == RoomTransitionPhase.Idle)
            {
                DroppedStaleCount++;
                return false;
            }
            Phase = RoomTransitionPhase.Transitioning;
            PendingEpoch = cmd.Epoch;
            ActiveCommand = cmd;
            AppliedTransitionCount++;
            toExecute = cmd;
            return true;
        }

        uint highestKnown = System.Math.Max(CurrentEpoch, PendingEpoch);
        if (CoalescedCommand.HasValue && CoalescedCommand.Value.Epoch > highestKnown)
            highestKnown = CoalescedCommand.Value.Epoch;

        if (cmd.Epoch <= CurrentEpoch && Phase == RoomTransitionPhase.Idle)
        {
            DroppedStaleCount++;
            return false;
        }

        if (cmd.Epoch <= highestKnown)
        {
            DroppedStaleCount++;
            return false;
        }

        if (Phase != RoomTransitionPhase.Idle)
        {
            // Coalesce to the newest authoritative epoch; never abort an in-flight fade mid-room.
            CoalescedCommand = cmd;
            CoalescedTransitionCount++;
            return false;
        }

        Phase = RoomTransitionPhase.Transitioning;
        PendingEpoch = cmd.Epoch;
        ActiveCommand = cmd;
        AppliedTransitionCount++;
        toExecute = cmd;
        return true;
    }

    /// <summary>
    /// Guest side: marks room placement completed for <paramref name="epoch"/>.
    /// If a newer host room change arrived mid-fade, returns it in <paramref name="nextCoalesced"/>
    /// (unless it already matches the target room, in which case we adopt its epoch cleanly).
    /// </summary>
    public bool CompleteGuestRoomPlacement(uint epoch, RoomCoord placedRoom, double now, out RoomChangeCommand? nextCoalesced)
    {
        nextCoalesced = null;

        if (epoch > CurrentEpoch)
            CurrentEpoch = epoch;
        CurrentRoom = placedRoom;
        PendingEpoch = 0;
        ActiveCommand = null;
        DoorImmunityUntil = now + DoorImmunitySeconds;

        if (CoalescedCommand.HasValue)
        {
            RoomChangeCommand pending = CoalescedCommand.Value;
            CoalescedCommand = null;

            if (pending.Target == placedRoom)
            {
                // Already in the latest target room (e.g. host bounced A->B->A while we stayed in A);
                // adopt latest epoch with zero extra transition!
                if (pending.Epoch > CurrentEpoch)
                    CurrentEpoch = pending.Epoch;
                Phase = RoomTransitionPhase.Idle;
                return false;
            }

            Phase = RoomTransitionPhase.Transitioning;
            PendingEpoch = pending.Epoch;
            ActiveCommand = pending;
            AppliedTransitionCount++;
            nextCoalesced = pending;
            return true;
        }

        Phase = RoomTransitionPhase.Idle;
        return false;
    }

    /// <summary>Only the outstanding placement can time out. A late watchdog cannot cancel its successor.</summary>
    public bool CancelGuestPlacement(uint epoch, out RoomChangeCommand? next)
    {
        next = null;
        if (Phase == RoomTransitionPhase.Idle || PendingEpoch != epoch)
            return false;

        next = CoalescedCommand;
        CoalescedCommand = null;
        ActiveCommand = next;
        PendingEpoch = next?.Epoch ?? 0;
        Phase = next.HasValue ? RoomTransitionPhase.Transitioning : RoomTransitionPhase.Idle;
        if (next.HasValue) AppliedTransitionCount++;
        return true;
    }

    public static EntryDirection InferEntryDirection(int prevX, int prevY, int curX, int curY)
    {
        // Boss and respawn coordinates are sentinels, sometimes near int.MinValue.
        long dx = (long)curX - prevX;
        long dy = (long)curY - prevY;
        if (System.Math.Abs(dy) >= System.Math.Abs(dx))
            return dy < 0 ? EntryDirection.North : EntryDirection.South;
        return dx < 0 ? EntryDirection.East : EntryDirection.West;
    }

    public bool ShouldAcceptSnapshot(uint snapshotEpoch)
    {
        if (SyncMutants.DisableSnapshotSeqAndEpoch)
            return true;
        return Phase == RoomTransitionPhase.Idle && snapshotEpoch == CurrentEpoch;
    }

    public bool ShouldBufferSnapshot(uint snapshotEpoch)
    {
        if (SyncMutants.DisableSnapshotSeqAndEpoch)
            return false;
        if (Phase == RoomTransitionPhase.Idle)
            return false;
        uint targetEpoch = CoalescedCommand.HasValue ? CoalescedCommand.Value.Epoch : PendingEpoch;
        return targetEpoch != 0 && snapshotEpoch == targetEpoch;
    }

    /// <summary>
    /// Resolves a Base/Church/DoorRoom EnterBuilding transition on Guest:
    /// 1) Nearest active candidate matching Destination within matchRadius (default 6u).
    /// 2) Fallback (when enabled): nearest active, then nearest inactive candidate matching Destination at any distance.
    /// 3) Final fallback (when enabled and allowManagerFallback): direct BiomeBaseManager location activation.
    /// </summary>
    public static DoorMatchResult ResolveBaseDoor(
        int targetDestination,
        NetVec3 hostDoorPos,
        IReadOnlyList<DoorCandidate> candidates,
        float matchRadius = 6f,
        bool allowManagerFallback = true)
    {
        float radiusSq = matchRadius * matchRadius;
        int bestExactIdx = -1;
        float bestExactSq = radiusSq;

        int bestActiveIdx = -1;
        float bestActiveSq = float.MaxValue;

        int bestAnyIdx = -1;
        float bestAnySq = float.MaxValue;

        if (candidates != null)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                DoorCandidate c = candidates[i];
                if (c.Destination != targetDestination)
                    continue;

                float dSq = NetVec3.SqrDistance(c.Position, hostDoorPos);
                if (c.Active && dSq < bestExactSq)
                {
                    bestExactSq = dSq;
                    bestExactIdx = c.Index;
                }
                if (c.Active && dSq < bestActiveSq)
                {
                    bestActiveSq = dSq;
                    bestActiveIdx = c.Index;
                }
                if (dSq < bestAnySq)
                {
                    bestAnySq = dSq;
                    bestAnyIdx = c.Index;
                }
            }
        }

        if (bestExactIdx >= 0)
            return new DoorMatchResult(DoorMatchMode.ExactRadius, bestExactIdx, MathF.Sqrt(bestExactSq));

        if (SyncMutants.DisableChurchDoorFallback)
            return new DoorMatchResult(DoorMatchMode.None, -1, float.PositiveInfinity);

        if (bestActiveIdx >= 0)
            return new DoorMatchResult(DoorMatchMode.DestinationFallback, bestActiveIdx, MathF.Sqrt(bestActiveSq));

        if (bestAnyIdx >= 0)
            return new DoorMatchResult(DoorMatchMode.DestinationFallback, bestAnyIdx, MathF.Sqrt(bestAnySq));

        if (allowManagerFallback)
            return new DoorMatchResult(DoorMatchMode.BiomeBaseManagerFallback, -1, 0f);

        return new DoorMatchResult(DoorMatchMode.None, -1, float.PositiveInfinity);
    }
}
