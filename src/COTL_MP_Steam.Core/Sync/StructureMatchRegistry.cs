using System;
using System.Collections.Generic;
using COTL_MP_Steam.Core.Math;

namespace COTL_MP_Steam.Core.Sync;

public readonly struct StructureRecord
{
    public readonly int StructureId;
    public readonly int StructureType;
    public readonly NetVec3 Position;
    public readonly bool IsSite;

    public StructureRecord(int structureId, int structureType, NetVec3 position, bool isSite)
    {
        StructureId = structureId;
        StructureType = structureType;
        Position = position;
        IsSite = isSite;
    }
}

public sealed class PendingStructureData
{
    public int StructureId { get; }
    public int StructureType { get; }
    public NetVec3 Position { get; }
    public byte[] Payload { get; set; }
    public double QueuedAt { get; set; }

    public PendingStructureData(int structureId, int structureType, NetVec3 position, byte[] payload, double queuedAt)
    {
        StructureId = structureId;
        StructureType = structureType;
        Position = position;
        Payload = payload;
        QueuedAt = queuedAt;
    }
}

/// <summary>
/// Structure & resource identity reconciliation registry:
/// 1) Authoritative StructureID primary match (when type matches)
/// 2) Fallback spatial match by (StructureType, isSite, nearest &lt;= 2.5u)
/// 3) Out-of-order StructureData pending queue (applied when structure arrives)
/// 4) Idempotent removal tombstone cache (eliminating duplicate removal noise & ghost respawns)
/// </summary>
public sealed class StructureMatchRegistry
{
    public const float DefaultFallbackRadius = 2.5f;
    public const float LegacyMatchRadius = 0.75f;
    public const double DefaultTombstoneTtlSeconds = 30.0;

    private readonly Dictionary<int, StructureRecord> _byId = new Dictionary<int, StructureRecord>();
    private readonly List<PendingStructureData> _pendingData = new List<PendingStructureData>();
    private readonly List<(int id, int type, NetVec3 pos, double expiresAt)> _tombstones =
        new List<(int, int, NetVec3, double)>();

    public int Count => _byId.Count;
    public int PendingDataCount => _pendingData.Count;

    public void Clear()
    {
        _byId.Clear();
        _pendingData.Clear();
        _tombstones.Clear();
    }

    public void Upsert(StructureRecord record)
    {
        _byId[record.StructureId] = record;
    }

    public bool RemoveLocal(int structureId) => _byId.Remove(structureId);

    /// <summary>
    /// Matches a structure by authoritative ID first, then falls back to nearest (type, isSite) within fallbackRadius.
    /// </summary>
    public bool TryMatch(
        int hostStructureId,
        int structureType,
        NetVec3 position,
        out StructureRecord matched,
        bool? isSite = null,
        float fallbackRadius = DefaultFallbackRadius)
    {
        if (!SyncMutants.DisableStructureIdPrimaryMatch && hostStructureId > 0 &&
            _byId.TryGetValue(hostStructureId, out StructureRecord exact) &&
            exact.StructureType == structureType &&
            (!isSite.HasValue || exact.IsSite == isSite.Value))
        {
            matched = exact;
            return true;
        }

        float radius = SyncMutants.DisableStructureIdPrimaryMatch ? LegacyMatchRadius : fallbackRadius;
        float bestSq = radius * radius;
        bool found = false;
        matched = default;

        foreach (StructureRecord rec in _byId.Values)
        {
            if (rec.StructureType != structureType)
                continue;
            if (isSite.HasValue && rec.IsSite != isSite.Value)
                continue;

            float dSq = NetVec3.SqrDistance(rec.Position, position);
            if (dSq < bestSq)
            {
                bestSq = dSq;
                matched = rec;
                found = true;
            }
        }

        return found;
    }

    public void QueuePendingData(int structureId, int structureType, NetVec3 position, byte[] payload, double now)
    {
        for (int i = 0; i < _pendingData.Count; i++)
        {
            PendingStructureData existing = _pendingData[i];
            bool sameId = structureId > 0 && existing.StructureId == structureId;
            bool sameSpot = existing.StructureType == structureType &&
                            NetVec3.SqrDistance(existing.Position, position) < 0.5625f;
            if (sameId || sameSpot)
            {
                existing.Payload = payload;
                existing.QueuedAt = now;
                return;
            }
        }
        _pendingData.Add(new PendingStructureData(structureId, structureType, position, payload, now));
    }

    public bool TryDequeuePendingData(int structureId, int structureType, NetVec3 position, out byte[] payload, float matchRadius = DefaultFallbackRadius)
    {
        float radiusSq = matchRadius * matchRadius;
        int bestIdx = -1;
        float bestSq = radiusSq;

        for (int i = 0; i < _pendingData.Count; i++)
        {
            PendingStructureData p = _pendingData[i];
            if (!SyncMutants.DisableStructureIdPrimaryMatch && structureId > 0 &&
                p.StructureId == structureId && p.StructureType == structureType)
            {
                bestIdx = i;
                break;
            }
            if (p.StructureType == structureType)
            {
                float dSq = NetVec3.SqrDistance(p.Position, position);
                if (dSq < bestSq)
                {
                    bestSq = dSq;
                    bestIdx = i;
                }
            }
        }

        if (bestIdx < 0)
        {
            payload = null;
            return false;
        }

        payload = _pendingData[bestIdx].Payload;
        _pendingData.RemoveAt(bestIdx);
        return true;
    }

    public void MarkRemoved(int structureId, int structureType, NetVec3 position, double now, double ttlSeconds = DefaultTombstoneTtlSeconds)
    {
        PruneTombstones(now);
        if (structureId > 0)
            _byId.Remove(structureId);
        _tombstones.Add((structureId, structureType, position, now + ttlSeconds));
    }

    public bool IsTombstoned(int structureId, int structureType, NetVec3 position, double now, float tolerance = DefaultFallbackRadius)
    {
        PruneTombstones(now);
        float tolSq = tolerance * tolerance;
        for (int i = 0; i < _tombstones.Count; i++)
        {
            var t = _tombstones[i];
            if (!SyncMutants.DisableStructureIdPrimaryMatch && structureId > 0 && t.id == structureId && t.type == structureType)
                return true;
            if (t.type == structureType && NetVec3.SqrDistance(t.pos, position) <= tolSq)
                return true;
        }
        return false;
    }

    public void PruneTombstones(double now)
    {
        for (int i = _tombstones.Count - 1; i >= 0; i--)
        {
            if (_tombstones[i].expiresAt <= now)
                _tombstones.RemoveAt(i);
        }
    }
}
