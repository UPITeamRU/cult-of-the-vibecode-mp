namespace COTL_MP_Steam.Core.Sync;

// Missing traffic is not an empty room. Only consecutive complete, current
// rosters may suppress an unmatched local spawn, including a scripted wave.
internal sealed class RoomRosterCoverage
{
    private uint _sequence;
    private bool _seen;
    private double _first = double.NegativeInfinity;
    private double _last = double.NegativeInfinity;
    private bool _empty;

    public void Reset()
    {
        _seen = false;
        _first = _last = double.NegativeInfinity;
    }

    public void Observe(uint sequence, double now, bool covered, bool empty)
    {
        if (_seen && unchecked((int)(sequence - _sequence)) <= 0)
            return;
        _sequence = sequence;
        _seen = true;
        if (!covered)
        {
            _first = _last = double.NegativeInfinity;
            return;
        }
        if (now - _last > 0.75 || empty != _empty)
            _first = now;
        _empty = empty;
        _last = now;
    }

    public bool Confirmed(double registeredAt, double now) =>
        now - _last < 0.6 && _last > registeredAt + 1.5 && _last - _first >= 0.5;
}
