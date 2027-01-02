using System.Collections.Generic;

namespace COTL_MP_Steam.Core.Sync;

/// <summary>
/// Original pooled Projectile settings captured before a mirrored activation mutates them,
/// so ObjectPool reuse never inherits poisoned flags on either host or client.
/// </summary>
public readonly struct ProjectilePoolSnapshot
{
    public readonly bool IsProjectilesParent;
    public readonly bool Explosive;
    public readonly bool CanParry;
    public readonly bool CanKnockBack;
    public readonly bool HomeInOnTarget;
    public readonly bool TemporaryHomeInOnTarget;
    public readonly float AngleNoiseAmplitude;

    public ProjectilePoolSnapshot(
        bool isProjectilesParent,
        bool explosive,
        bool canParry,
        bool canKnockBack,
        bool homeInOnTarget,
        bool temporaryHomeInOnTarget,
        float angleNoiseAmplitude)
    {
        IsProjectilesParent = isProjectilesParent;
        Explosive = explosive;
        CanParry = canParry;
        CanKnockBack = canKnockBack;
        HomeInOnTarget = homeInOnTarget;
        TemporaryHomeInOnTarget = temporaryHomeInOnTarget;
        AngleNoiseAmplitude = angleNoiseAmplitude;
    }
}

/// <summary>
/// Tracks active mirrored-effect activations using an explicit call-stack scope rather than
/// a global wall-clock time window, and stores pre-mutation projectile flags per leased object
/// so pooled slots are cleanly restored on disable/recycle on both host and guest.
/// </summary>
public sealed class MirroredEffectPool
{
    private int _scopeDepth;
    private readonly HashSet<int> _markedKeys = new HashSet<int>();
    private readonly Dictionary<int, ProjectilePoolSnapshot> _savedProjectileFlags = new Dictionary<int, ProjectilePoolSnapshot>();

    public bool IsMirroringScopeActive => _scopeDepth > 0;
    public int MarkedCount => _markedKeys.Count;
    public int SavedFlagsCount => _savedProjectileFlags.Count;

    public void EnterMirrorScope()
    {
        _scopeDepth++;
    }

    public void ExitMirrorScope()
    {
        if (_scopeDepth > 0)
        {
            _scopeDepth--;
        }
    }

    public bool ShouldMarkOnAppear(bool isRemoteOwned)
    {
        return _scopeDepth > 0 || isRemoteOwned;
    }

    public bool Mark(int objectKey)
    {
        return _markedKeys.Add(objectKey);
    }

    public bool IsMarked(int objectKey)
    {
        return _markedKeys.Contains(objectKey);
    }

    /// <summary>
    /// Captures the original pooled Projectile flags only once per active mirrored lease,
    /// preventing repeated appear hooks (OnEnable + Start + SetOwner) from overwriting the
    /// true defaults with already-mutated mirrored flags.
    /// </summary>
    public bool SaveOriginalFlagsIfNeeded(int objectKey, ProjectilePoolSnapshot original)
    {
        if (_savedProjectileFlags.ContainsKey(objectKey))
        {
            return false;
        }
        _savedProjectileFlags[objectKey] = original;
        return true;
    }

    public bool TryRelease(int objectKey, out ProjectilePoolSnapshot originalFlags, out bool hasOriginalFlags)
    {
        bool wasMarked = _markedKeys.Remove(objectKey);
        hasOriginalFlags = _savedProjectileFlags.TryGetValue(objectKey, out originalFlags);
        if (hasOriginalFlags)
        {
            _savedProjectileFlags.Remove(objectKey);
        }
        return wasMarked || hasOriginalFlags;
    }

    public void Reset()
    {
        _scopeDepth = 0;
        _markedKeys.Clear();
        _savedProjectileFlags.Clear();
    }
}
