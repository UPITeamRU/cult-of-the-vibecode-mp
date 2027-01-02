namespace COTL_MP_Steam.Core.Sync;

// Each bit is a network slot, never a client's local character index.
internal sealed class ArrivalWindow
{
    public uint Epoch { get; private set; }
    public int Seen { get; private set; }
    public float Deadline { get; private set; }
    public bool Waiting { get; private set; }
    private float _earliest;

    public void Begin(uint epoch, float now)
    {
        if (Epoch == epoch) return;
        Epoch = epoch;
        Seen = 0;
        Waiting = true;
        Deadline = now + 12f;
        _earliest = now + 0.75f;
    }

    public void Observe(uint epoch, int slot)
    {
        if (Waiting && epoch == Epoch && (uint)slot < PartySlots.MaxSupportedPlayers)
            Seen |= 1 << slot;
    }

    public void Update(int expected, float now)
    {
        if (now >= Deadline || (now >= _earliest && (Seen & expected) == expected))
            Waiting = false;
    }
}
