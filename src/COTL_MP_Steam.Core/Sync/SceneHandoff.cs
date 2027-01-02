using System;

namespace COTL_MP_Steam.Core.Sync;

/// <summary>Join ordered scene instructions and bulk saves, which may arrive in either order.
/// A newer epoch supersedes any unmatched half. A pair can be consumed only once.</summary>
internal sealed class SceneHandoff<T> where T : class
{
    private uint _epoch;
    private Action<T> _follow;
    private T _world;
    private bool _consumed;

    public bool Pending => _follow != null || _world != null;

    public void Reset()
    {
        _epoch = 0;
        _consumed = false;
        _follow = null;
        _world = null;
    }

    private bool Accept(uint epoch)
    {
        if (epoch == 0 || epoch < _epoch) return false;
        if (epoch > _epoch)
        {
            Reset();
            _epoch = epoch;
        }
        return !_consumed;
    }

    public bool Announce(uint epoch, Action<T> follow)
    {
        if (!Accept(epoch) || _follow != null) return false;
        _follow = follow;
        return true;
    }

    public void Receive(uint epoch, T world)
    {
        if (Accept(epoch)) _world ??= world;
    }

    public bool TryStart(bool busy)
    {
        if (busy || _follow == null || _world == null) return false;
        var follow = _follow;
        var world = _world;
        _follow = null;
        _world = null;
        _consumed = true;
        follow(world);
        return true;
    }
}
