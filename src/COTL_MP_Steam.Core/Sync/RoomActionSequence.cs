namespace COTL_MP_Steam.Core.Sync;

// Each reliable action stream has independent, session-wide sequence numbers.
internal sealed class RoomActionSequence
{
    private uint _last;

    public bool Accept(uint currentEpoch, uint epoch, uint sequence)
    {
        if (epoch != currentEpoch || sequence == 0 || (_last != 0 && unchecked((int)(sequence - _last)) <= 0))
            return false;
        _last = sequence;
        return true;
    }
}
