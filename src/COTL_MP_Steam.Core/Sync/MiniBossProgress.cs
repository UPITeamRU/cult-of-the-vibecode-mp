using System;

namespace COTL_MP_Steam.Core.Sync;

// An encounter owns its actors. Two identical enemies in a double fight
// have different slots even when their initial positions are identical.
internal sealed class MiniBossProgress
{
    private const string Prefix = "@miniboss/";
    public static string SlotKey(string controller, int slot) =>
        Prefix + slot + "/" + EnemyMatchRegistry.NormalizePrefabName(controller);

    public static bool IsSlot(string key) => key != null && key.StartsWith(Prefix, StringComparison.Ordinal);

    public uint Epoch { get; private set; }
    public string Name { get; private set; }
    public bool Started { get; private set; }
    public bool Fighting { get; private set; }
    public uint Dead { get; private set; }
    public bool Recruited { get; private set; }
    private uint _applied;

    public bool Observe(uint currentEpoch, uint epoch, string name, bool started, bool fighting, uint dead, bool recruited)
    {
        if (string.IsNullOrEmpty(name) || unchecked((int)(epoch - currentEpoch)) < 0 ||
            (Name != null && unchecked((int)(epoch - Epoch)) < 0))
            return false;
        if (Name == null || epoch != Epoch)
        {
            Epoch = epoch;
            Name = name;
            Started = Fighting = Recruited = false;
            Dead = _applied = 0;
        }
        if (Name != name)
            return false;
        Started |= started || fighting;
        Fighting |= fighting;
        Dead |= dead;
        Recruited |= recruited;
        return true;
    }

    public bool Matches(uint epoch, string name) => Name != null && Epoch == epoch && Name == name;

    public bool NeedsDeath(int slot) => (uint)slot < 32 && (Dead & ~_applied & (1u << slot)) != 0;

    public void Applied(int slot) => _applied |= 1u << slot;
}
