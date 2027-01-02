namespace COTL_MP_Steam.Core.Sync;

/// <summary>One return per world map opened by the local base teleporter.</summary>
internal sealed class PentagramReturn
{
    private uint? _epoch;
    private double _waitUntil;

    public bool Active => _epoch.HasValue;

    public void Open(uint epoch)
    {
        _epoch = epoch;
        _waitUntil = 0;
    }

    public void RequestTravel(double now)
    {
        if (Active) _waitUntil = now + 12;
    }

    public void Clear() => _epoch = null;

    public bool TryReturn(uint epoch, double now, bool mapOpen, bool travelling, bool blocked)
    {
        if (travelling || epoch != _epoch) Clear();
        if (!Active || mapOpen || blocked || now < _waitUntil) return false;
        Clear();
        return true;
    }
}
