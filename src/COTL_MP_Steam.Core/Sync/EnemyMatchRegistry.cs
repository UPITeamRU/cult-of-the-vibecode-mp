using System;
using System.Collections.Generic;
using COTL_MP_Steam.Core.Math;

namespace COTL_MP_Steam.Core.Sync;

public sealed class HostEnemyRecord
{
    public int NetId { get; }
    public uint RoomEpoch { get; }
    public string CleanPrefabName { get; }
    public NetVec3 InitialSpawnPos { get; }
    public NetVec3 LastSnapshotPos { get; set; }
    public bool IsBoss { get; set; }
    public bool IsDead { get; set; }
    public bool IsGone { get; set; }
    public int? BoundLocalKey { get; set; }
    public double SpawnReceivedAt { get; }

    public HostEnemyRecord(
        int netId,
        uint roomEpoch,
        string cleanPrefabName,
        NetVec3 spawnPos,
        bool isBoss,
        double receivedAt)
    {
        NetId = netId;
        RoomEpoch = roomEpoch;
        CleanPrefabName = EnemyMatchRegistry.NormalizePrefabName(cleanPrefabName);
        InitialSpawnPos = spawnPos;
        LastSnapshotPos = spawnPos;
        IsBoss = isBoss;
        SpawnReceivedAt = receivedAt;
    }
}

public sealed class LocalEnemyRecord
{
    public int LocalKey { get; }
    public string CleanPrefabName { get; }
    public NetVec3 SpawnPos { get; }
    public bool IsBoss { get; set; }
    public double RegisteredAt { get; }
    public int? BoundNetId { get; set; }
    public bool HiddenAsOrphan { get; set; }

    public LocalEnemyRecord(int localKey, string cleanPrefabName, NetVec3 spawnPos, bool isBoss, double registeredAt)
    {
        LocalKey = localKey;
        CleanPrefabName = EnemyMatchRegistry.NormalizePrefabName(cleanPrefabName);
        SpawnPos = spawnPos;
        IsBoss = isBoss;
        RegisteredAt = registeredAt;
    }
}

/// <summary>
/// Epoch-scoped, monotonic host-ID enemy & boss identity registry with 1-to-1 greedy
/// minimum-distance matching (retaining original spawn position separately from live snapshots)
/// and strict boss non-hiding invariant.
/// </summary>
public sealed class EnemyMatchRegistry
{
    public const float DefaultPass2MaxRadius = 18f;

    private readonly Dictionary<int, HostEnemyRecord> _hostByNetId = new Dictionary<int, HostEnemyRecord>();
    private readonly Dictionary<int, LocalEnemyRecord> _localByKey = new Dictionary<int, LocalEnemyRecord>();
    private readonly HashSet<int> _deadOrGoneNetIds = new HashSet<int>();

    private int _nextHostNetId = 1;
    public uint RoomEpoch { get; private set; } = 1;

    public int HostCount => _hostByNetId.Count;
    public int LocalCount => _localByKey.Count;

    public static string NormalizePrefabName(string name)
    {
        if (string.IsNullOrEmpty(name)) return string.Empty;
        string s = name;
        int cloneIdx = s.IndexOf("(Clone)", StringComparison.Ordinal);
        if (cloneIdx >= 0)
        {
            s = s.Substring(0, cloneIdx);
        }
        s = s.Trim();
        // Strip Unity Editor duplicate suffixes " (1)", " (2)", ..., " (8)" (can appear before or after "(Clone)")
        while (s.Length >= 4 && s[s.Length - 1] == ')')
        {
            int open = s.LastIndexOf(" (", StringComparison.Ordinal);
            if (open <= 0) break;
            bool allDigits = true;
            for (int i = open + 2; i < s.Length - 1; i++)
            {
                if (s[i] < '0' || s[i] > '9')
                {
                    allDigits = false;
                    break;
                }
            }
            if (!allDigits) break;
            s = s.Substring(0, open).TrimEnd();
        }
        return s;
    }

    public void AdvanceEpoch(uint newEpoch)
    {
        if (RoomEpoch != newEpoch)
            _nextHostNetId = 1;
        RoomEpoch = newEpoch;
        _hostByNetId.Clear();
        _localByKey.Clear();
        _deadOrGoneNetIds.Clear();
    }

    /// <summary>
    /// Clears guest local enemy bindings on room exit without wiping Host spawns that already
    /// arrived for the new room epoch during the fade.
    /// </summary>
    public void ClearLocalRecordsOnly()
    {
        _localByKey.Clear();
        foreach (HostEnemyRecord host in _hostByNetId.Values)
        {
            host.BoundLocalKey = null;
        }
    }

    public void Clear()
    {
        RoomEpoch = 1;
        _hostByNetId.Clear();
        _localByKey.Clear();
        _deadOrGoneNetIds.Clear();
        _nextHostNetId = 1;
    }

    /// <summary>
    /// Host side: assigns an authoritative monotonic netId for a newly enabled enemy in the current epoch.
    /// </summary>
    public int RegisterHostEnemy(int localKey, string cleanPrefabName, NetVec3 pos, bool isBoss, double now)
    {
        if (_localByKey.TryGetValue(localKey, out LocalEnemyRecord existing) && existing.BoundNetId.HasValue)
            return existing.BoundNetId.Value;

        int netId = SyncMutants.UseQuantizedHashEnemyIdAndHideOrphans
            ? LegacyQuantizedHash(cleanPrefabName, pos)
            : _nextHostNetId++;

        var hostRec = new HostEnemyRecord(netId, RoomEpoch, cleanPrefabName, pos, isBoss, now)
        {
            BoundLocalKey = localKey
        };
        var localRec = new LocalEnemyRecord(localKey, cleanPrefabName, pos, isBoss, now)
        {
            BoundNetId = netId
        };

        _hostByNetId[netId] = hostRec;
        _localByKey[localKey] = localRec;
        return netId;
    }

    /// <summary>
    /// Guest side: records an authoritative EnemySpawn from the host without losing InitialSpawnPos.
    /// </summary>
    public bool OnHostEnemySpawn(int netId, uint roomEpoch, string cleanPrefabName, NetVec3 spawnPos, bool isBoss, double now)
    {
        if (roomEpoch != 0 && roomEpoch != RoomEpoch)
            return false;
        if (_deadOrGoneNetIds.Contains(netId))
            return false;

        if (!_hostByNetId.TryGetValue(netId, out HostEnemyRecord rec))
        {
            rec = new HostEnemyRecord(netId, roomEpoch == 0 ? RoomEpoch : roomEpoch, cleanPrefabName, spawnPos, isBoss, now);
            _hostByNetId[netId] = rec;
        }
        else if (isBoss)
        {
            rec.IsBoss = true;
        }
        return true;
    }

    /// <summary>
    /// Guest side: updates live snapshot position without overwriting InitialSpawnPos.
    /// </summary>
    public bool UpdateHostSnapshotPos(int netId, uint roomEpoch, NetVec3 livePos)
    {
        if (roomEpoch != 0 && roomEpoch != RoomEpoch)
            return false;
        if (_hostByNetId.TryGetValue(netId, out HostEnemyRecord rec) && !rec.IsDead && !rec.IsGone)
        {
            rec.LastSnapshotPos = livePos;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Guest side: registers a locally spawned enemy and attempts immediate 1-to-1 match.
    /// Returns bound host netId if matched, or null if still awaiting host spawn.
    /// </summary>
    public int? RegisterGuestLocalEnemy(int localKey, string cleanPrefabName, NetVec3 localPos, bool isBoss, double now, float maxMatchRadius = 8f, int requestedNetId = 0)
    {
        if (!_localByKey.TryGetValue(localKey, out LocalEnemyRecord localRec))
        {
            localRec = new LocalEnemyRecord(localKey, cleanPrefabName, localPos, isBoss, now);
            _localByKey[localKey] = localRec;
        }
        else if (isBoss)
        {
            localRec.IsBoss = true;
        }

        if (localRec.BoundNetId.HasValue)
            return localRec.BoundNetId;

        // A fallback spawned for an explicit ID must not steal a sibling's
        // match when two enemies share a spawn point or use an asset alias.
        if (requestedNetId != 0)
        {
            if (!_hostByNetId.TryGetValue(requestedNetId, out HostEnemyRecord requested) ||
                requested.IsDead || requested.IsGone || requested.BoundLocalKey.HasValue)
                return null;
            Bind(requested, localRec);
            return requestedNetId;
        }

        if (SyncMutants.UseQuantizedHashEnemyIdAndHideOrphans)
        {
            // Mutant: legacy quantized 0.5u hash only — 0.26u drift fails to match!
            int hashId = LegacyQuantizedHash(cleanPrefabName, localPos);
            if (_hostByNetId.TryGetValue(hashId, out HostEnemyRecord exact) && !exact.BoundLocalKey.HasValue && !exact.IsDead && !exact.IsGone)
            {
                Bind(exact, localRec);
                return exact.NetId;
            }
            return null;
        }

        ReconcileAll(maxMatchRadius);
        return localRec.BoundNetId;
    }

    /// <summary>
    /// Performs global greedy minimum-distance 1-to-1 matching across all unbound local enemies
    /// and unbound host spawns of the same cleanPrefabName (matching against both InitialSpawnPos
    /// and LastSnapshotPos, with unique-boss fallback when both local and host are bosses).
    /// Hidden orphans are never resurrected and bosses are never mixed with non-bosses.
    /// </summary>
    public int ReconcileAll(float maxMatchRadius = 8f, float pass2MaxRadius = DefaultPass2MaxRadius)
    {
        if (SyncMutants.UseQuantizedHashEnemyIdAndHideOrphans)
            return 0;

        float maxRadiusSq = maxMatchRadius * maxMatchRadius;
        float pass2MaxRadiusSq = pass2MaxRadius * pass2MaxRadius;
        var pass1 = new List<(HostEnemyRecord host, LocalEnemyRecord local, float distSq)>();

        foreach (LocalEnemyRecord local in _localByKey.Values)
        {
            if (local.BoundNetId.HasValue || local.HiddenAsOrphan) continue;
            foreach (HostEnemyRecord host in _hostByNetId.Values)
            {
                if (host.BoundLocalKey.HasValue || host.IsDead || host.IsGone) continue;
                if (local.IsBoss != host.IsBoss) continue;
                if (!string.Equals(host.CleanPrefabName, local.CleanPrefabName, StringComparison.Ordinal))
                    continue;

                float dInit = NetVec3.SqrDistance2D(local.SpawnPos, host.InitialSpawnPos);
                float dLive = NetVec3.SqrDistance2D(local.SpawnPos, host.LastSnapshotPos);
                float best = System.Math.Min(dInit, dLive);
                bool bossFallback = local.IsBoss && host.IsBoss;
                if (best <= maxRadiusSq || bossFallback)
                {
                    pass1.Add((host, local, best));
                }
            }
        }

        pass1.Sort((a, b) => a.distSq.CompareTo(b.distSq));

        int matched = 0;
        for (int i = 0; i < pass1.Count; i++)
        {
            var (host, local, _) = pass1[i];
            if (host.BoundLocalKey.HasValue || local.BoundNetId.HasValue)
                continue;
            Bind(host, local);
            matched++;
        }

        // Pass 2: bounded room-wide greedy min-distance match for remaining visible unbound same-prefab enemies
        // (prevents hiding a valid local enemy AND spawning a duplicate when host moved > maxMatchRadius before guest loaded,
        // while refusing to resurrect HiddenAsOrphan entries or match across unbounded distances / boss classes).
        var pass2 = new List<(HostEnemyRecord host, LocalEnemyRecord local, float distSq)>();
        foreach (LocalEnemyRecord local in _localByKey.Values)
        {
            if (local.BoundNetId.HasValue || local.HiddenAsOrphan) continue;
            foreach (HostEnemyRecord host in _hostByNetId.Values)
            {
                if (host.BoundLocalKey.HasValue || host.IsDead || host.IsGone) continue;
                if (local.IsBoss != host.IsBoss) continue;
                if (!string.Equals(host.CleanPrefabName, local.CleanPrefabName, StringComparison.Ordinal))
                    continue;

                float dInit = NetVec3.SqrDistance2D(local.SpawnPos, host.InitialSpawnPos);
                float dLive = NetVec3.SqrDistance2D(local.SpawnPos, host.LastSnapshotPos);
                float best = System.Math.Min(dInit, dLive);
                if (best <= pass2MaxRadiusSq)
                {
                    pass2.Add((host, local, best));
                }
            }
        }

        pass2.Sort((a, b) => a.distSq.CompareTo(b.distSq));
        for (int i = 0; i < pass2.Count; i++)
        {
            var (host, local, _) = pass2[i];
            if (host.BoundLocalKey.HasValue || local.BoundNetId.HasValue)
                continue;
            Bind(host, local);
            matched++;
        }

        return matched;
    }

    private static void Bind(HostEnemyRecord host, LocalEnemyRecord local)
    {
        host.BoundLocalKey = local.LocalKey;
        local.BoundNetId = host.NetId;
        local.HiddenAsOrphan = false;
        if (host.IsBoss || local.IsBoss)
        {
            host.IsBoss = true;
            local.IsBoss = true;
        }
    }

    public bool TryGetLocalKey(int netId, out int localKey)
    {
        if (_hostByNetId.TryGetValue(netId, out HostEnemyRecord rec) && rec.BoundLocalKey.HasValue)
        {
            localKey = rec.BoundLocalKey.Value;
            return true;
        }
        localKey = 0;
        return false;
    }

    public bool TryGetNetId(int localKey, out int netId)
    {
        if (_localByKey.TryGetValue(localKey, out LocalEnemyRecord rec) && rec.BoundNetId.HasValue)
        {
            netId = rec.BoundNetId.Value;
            return true;
        }
        netId = 0;
        return false;
    }

    public bool TryGetHostRecord(int netId, out HostEnemyRecord record) => _hostByNetId.TryGetValue(netId, out record);

    public bool TryGetLocalRecord(int localKey, out LocalEnemyRecord record) => _localByKey.TryGetValue(localKey, out record);

    /// <summary>
    /// Determines whether an unbound local enemy should be hidden as an orphan.
    /// INVARIANT: Bosses are NEVER hidden by orphan timers (unless mutant enabled).
    /// </summary>
    public bool ShouldHideOrphan(int localKey, double now, double orphanSeconds = 4.0, float pass2MaxRadius = DefaultPass2MaxRadius)
    {
        if (!_localByKey.TryGetValue(localKey, out LocalEnemyRecord local))
            return false;
        if (local.BoundNetId.HasValue)
            return false;
        if (now - local.RegisteredAt < orphanSeconds)
            return false;

        if (SyncMutants.UseQuantizedHashEnemyIdAndHideOrphans)
        {
            local.HiddenAsOrphan = true;
            return true;
        }

        if (local.IsBoss)
            return false;

        // Also never hide if a matchable unbound host spawn of the same prefab and boss class exists within pass2 range.
        float pass2MaxRadiusSq = pass2MaxRadius * pass2MaxRadius;
        foreach (HostEnemyRecord host in _hostByNetId.Values)
        {
            if (!host.BoundLocalKey.HasValue && !host.IsDead && !host.IsGone &&
                host.IsBoss == local.IsBoss &&
                string.Equals(host.CleanPrefabName, local.CleanPrefabName, StringComparison.Ordinal))
            {
                float dInit = NetVec3.SqrDistance2D(local.SpawnPos, host.InitialSpawnPos);
                float dLive = NetVec3.SqrDistance2D(local.SpawnPos, host.LastSnapshotPos);
                if (System.Math.Min(dInit, dLive) <= pass2MaxRadiusSq)
                {
                    return false;
                }
            }
        }

        local.HiddenAsOrphan = true;
        return true;
    }

    // A Unity pool reuses instance IDs. Drop both sides of the lease, but
    // retain host records so a lost local object can be replaced in-room.
    public void RemoveLocal(int localKey)
    {
        if (!_localByKey.TryGetValue(localKey, out LocalEnemyRecord local)) return;
        _localByKey.Remove(localKey);
        if (local.BoundNetId.HasValue &&
            _hostByNetId.TryGetValue(local.BoundNetId.Value, out HostEnemyRecord host) &&
            host.BoundLocalKey == localKey)
            host.BoundLocalKey = null;
    }

    public bool MarkDead(int netId)
    {
        if (_deadOrGoneNetIds.Contains(netId))
            return false;
        _deadOrGoneNetIds.Add(netId);
        if (_hostByNetId.TryGetValue(netId, out HostEnemyRecord rec))
        {
            rec.IsDead = true;
            if (rec.BoundLocalKey.HasValue)
                RemoveLocal(rec.BoundLocalKey.Value);
        }
        return true;
    }

    public bool MarkGone(int netId)
    {
        if (_deadOrGoneNetIds.Contains(netId))
            return false;
        _deadOrGoneNetIds.Add(netId);
        if (_hostByNetId.TryGetValue(netId, out HostEnemyRecord rec))
        {
            rec.IsGone = true;
            if (rec.BoundLocalKey.HasValue)
                RemoveLocal(rec.BoundLocalKey.Value);
        }
        return true;
    }

    public int CountActiveBosses()
    {
        int count = 0;
        foreach (HostEnemyRecord host in _hostByNetId.Values)
        {
            if (host.IsBoss && !host.IsDead && !host.IsGone)
                count++;
        }
        return count;
    }

    public int CountBoundActiveBosses()
    {
        int count = 0;
        foreach (HostEnemyRecord host in _hostByNetId.Values)
        {
            if (host.IsBoss && !host.IsDead && !host.IsGone && host.BoundLocalKey.HasValue)
                count++;
        }
        return count;
    }

    public int CountHiddenOrphans()
    {
        int count = 0;
        foreach (LocalEnemyRecord local in _localByKey.Values)
        {
            if (local.HiddenAsOrphan) count++;
        }
        return count;
    }

    public static int LegacyQuantizedHash(string cleanPrefabName, NetVec3 pos)
    {
        int qx = (int)MathF.Round(pos.X * 2f);
        int qy = (int)MathF.Round(pos.Y * 2f);
        string key = $"{cleanPrefabName}|{qx}|{qy}";
        uint h = 2166136261u;
        for (int i = 0; i < key.Length; i++)
        {
            h ^= key[i];
            h *= 16777619u;
        }
        return unchecked((int)h);
    }
}
