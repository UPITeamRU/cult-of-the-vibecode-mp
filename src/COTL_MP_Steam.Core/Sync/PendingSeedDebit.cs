namespace COTL_MP_Steam.Core.Sync;

// The selector queues the animation and spends one seed in the same frame.
// This is the only debit superseded by the host's planting transaction.
internal sealed class PendingSeedDebit
{
    private int _frame = -1;
    private int _seed;

    public void Expect(int frame, int seed)
    {
        _frame = frame;
        _seed = seed;
    }

    public void Clear() => _frame = -1;

    public bool Consume(int frame, int type, int quantity, int reserved)
    {
        if (_frame != frame || type != _seed || quantity != -1 || reserved != 0)
            return false;
        Clear();
        return true;
    }
}
