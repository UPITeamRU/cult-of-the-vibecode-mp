using System;
using COTL_MP_Steam.Core.Math;

namespace COTL_MP_Steam.Core.Sync;

public readonly struct SpawnResolution
{
    public readonly NetVec3 Position;
    public readonly bool WasClamped;
    public readonly bool InBounds;

    public SpawnResolution(NetVec3 position, bool wasClamped, bool inBounds)
    {
        Position = position;
        WasClamped = wasClamped;
        InBounds = inBounds;
    }
}

/// <summary>
/// Authoritative, previous-room-independent guest spawn point resolver.
/// Guarantees guest always spawns inside roomBounds (with inset margin), near hostSpawn,
/// stepped slightly inward from door triggers, and never inherits previous-room coordinates.
/// </summary>
public static class SpawnPointResolver
{
    public const float DefaultInset = 0.75f;
    public const float DefaultMaxOffset = 1.5f;

    public static SpawnResolution ResolveGuestSpawn(
        NetVec3 hostSpawn,
        EntryDirection entryDir,
        NetVec3 prevGuestPos,
        RoomBounds2D roomBounds,
        float inset = DefaultInset,
        float maxOffset = DefaultMaxOffset)
        => ResolveGuestSpawn(hostSpawn, entryDir, prevGuestPos, roomBounds, inset, maxOffset, 1);

    public static SpawnResolution ResolveGuestSpawn(NetVec3 hostSpawn, EntryDirection entryDir,
        NetVec3 prevGuestPos, RoomBounds2D roomBounds, float inset, float maxOffset, int guestSlot)
    {
        if (SyncMutants.UsePreviousRoomGuestSpawn)
        {
            // Mutant reproducing legacy v0.1.0 MainPlayerPatches + PlacePlayer bug
            // where Goat is positioned at previous-room coordinates without clamping.
            bool ok = roomBounds == null || !roomBounds.IsValid || roomBounds.Contains(prevGuestPos, inset);
            return new SpawnResolution(prevGuestPos, wasClamped: false, inBounds: ok);
        }

        bool hasBounds = roomBounds != null && roomBounds.IsValid;
        float effInset = System.Math.Max(0f, inset);
        float effMaxOffset = System.Math.Max(0.25f, maxOffset);

        // Anchor host spawn inside valid bounds first (in case host stood right on door threshold).
        NetVec3 safeHost = hasBounds ? roomBounds.ClampInside(hostSpawn, effInset) : hostSpawn;
        bool hostWasClamped = hasBounds && NetVec3.SqrDistance2D(safeHost, hostSpawn) > 1e-4f;

        NetVec2 inward = entryDir.InwardVector();
        if (inward.SqrMagnitude < 1e-4f && hasBounds)
        {
            NetVec2 toCenter = roomBounds.Center - safeHost.XY;
            inward = toCenter.SqrMagnitude > 1e-4f ? toCenter.Normalized : new NetVec2(0f, -1f);
        }
        NetVec2 lateral = entryDir.LateralVector();

        float latStep = System.Math.Min(0.85f, effMaxOffset * 0.6f);
        float inStep = System.Math.Min(0.45f, effMaxOffset * 0.35f);
        float straightStep = System.Math.Min(0.9f, effMaxOffset * 0.7f);

        // Candidate list is 100% independent of prevGuestPos.
        NetVec2[] candidates = new NetVec2[]
        {
            safeHost.XY + lateral * latStep + inward * inStep,
            safeHost.XY - lateral * latStep + inward * inStep,
            safeHost.XY + inward * straightStep,
            safeHost.XY + lateral * (latStep * 0.5f),
            safeHost.XY - lateral * (latStep * 0.5f),
            safeHost.XY
        };

        // Prefer opposite sides for the first two guests and the centre for the third.
        // Keep the original bounds checks and fallback order at narrow doors.
        if (guestSlot == 2 || guestSlot == 3)
            (candidates[0], candidates[guestSlot - 1]) = (candidates[guestSlot - 1], candidates[0]);
        for (int i = 0; i < candidates.Length; i++)
        {
            NetVec2 c = candidates[i];
            if (NetVec2.Distance(c, safeHost.XY) > effMaxOffset + 1e-3f)
                continue;
            if (!hasBounds || roomBounds.Contains(c, effInset))
            {
                return new SpawnResolution(
                    new NetVec3(c.X, c.Y, hostSpawn.Z),
                    wasClamped: hostWasClamped,
                    inBounds: true);
            }
        }

        // Tight room fallback: clamp candidate stepped inward from safeHost.
        NetVec2 fallbackRaw = safeHost.XY + inward * inStep;
        NetVec2 clamped = hasBounds ? roomBounds.ClampInside(fallbackRaw, effInset) : fallbackRaw;
        if (NetVec2.Distance(clamped, safeHost.XY) > effMaxOffset)
        {
            NetVec2 dir = (clamped - safeHost.XY).Normalized;
            NetVec2 bounded = safeHost.XY + dir * effMaxOffset;
            clamped = hasBounds ? roomBounds.ClampInside(bounded, effInset) : bounded;
        }

        var finalPos = new NetVec3(clamped.X, clamped.Y, hostSpawn.Z);
        bool finalInBounds = !hasBounds || roomBounds.Contains(finalPos, effInset);
        return new SpawnResolution(finalPos, wasClamped: true, inBounds: finalInBounds);
    }
}
