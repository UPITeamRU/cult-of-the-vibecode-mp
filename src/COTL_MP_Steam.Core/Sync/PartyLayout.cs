using System;
using System.Collections.Generic;
using System.Linq;

namespace COTL_MP_Steam.Core.Sync;

// Maps host-assigned network slots (0 = host, 1..3 = guests) to the local character index
// (PlayerFarming.playerID / PlayerFarming.players index) on this machine.
// Host machine: identity (local 0 = lamb, local 1..3 = guest puppets).
// Guest machine: local 0 = host puppet, local 1 = this guest's own goat (vanilla always spawns it as slot 1),
// other guests' puppets take the remaining local slots 2..3 in ascending network-slot order.
internal sealed class PartyLayout
{
    public const int HostNetSlot = 0;
    public const int ClientLocalGoatIndex = 1;

    private readonly bool _isClient;
    private readonly int _localSlot;
    private readonly Dictionary<int, int> _localByNet = new();
    private readonly Dictionary<int, int> _netByLocal = new();

    public PartyLayout(bool isClient, int localSlot, IEnumerable<int> guestNetSlots = null)
    {
        _isClient = isClient;
        _localSlot = isClient ? System.Math.Clamp(localSlot, 1, PartySlots.MaxSupportedPlayers - 1) : 0;
        Rebuild(guestNetSlots ?? Array.Empty<int>());
    }

    public IReadOnlyDictionary<int, int> LocalByNet => _localByNet;

    public void Rebuild(IEnumerable<int> guestNetSlots)
    {
        _localByNet.Clear();
        _netByLocal.Clear();
        if (!_isClient)
        {
            // Host: net slot == local index for every slot (0 = lamb, 1..3 = puppets).
            for (int i = 0; i < PartySlots.MaxSupportedPlayers; i++)
            {
                _localByNet[i] = i;
                _netByLocal[i] = i;
            }
            return;
        }

        _localByNet[HostNetSlot] = 0;
        _netByLocal[0] = HostNetSlot;
        _localByNet[_localSlot] = ClientLocalGoatIndex;
        _netByLocal[ClientLocalGoatIndex] = _localSlot;

        int nextLocal = 2;
        foreach (int net in guestNetSlots.Distinct().Where(s => s >= 1 && s <= PartySlots.MaxSupportedPlayers - 1 && s != _localSlot).OrderBy(s => s))
        {
            if (nextLocal >= PartySlots.MaxSupportedPlayers)
                break;
            _localByNet[net] = nextLocal;
            _netByLocal[nextLocal] = net;
            nextLocal++;
        }
    }

    // Local character index for a network slot; -1 when that slot is not present on this machine.
    public int LocalIndexFor(int netSlot) => _localByNet.TryGetValue(netSlot, out int i) ? i : -1;

    public int NetworkSlotFor(int localIndex) => _netByLocal.TryGetValue(localIndex, out int s) ? s : -1;
}
