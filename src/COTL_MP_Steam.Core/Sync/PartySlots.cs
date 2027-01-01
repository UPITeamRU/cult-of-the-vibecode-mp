using System;
using System.Collections.Generic;

namespace COTL_MP_Steam.Core.Sync;

// Slot table for the star-topology session: the host is slot 0, guests get slots 1..MaxGuests.
// Pure logic (no Unity) so the 3-4 player limits are covered by unit tests.
internal sealed class PartySlots
{
    public const int HostSlot = 0;
    public const int MaxSupportedPlayers = 4;

    private readonly SortedDictionary<byte, ulong> _guestBySlot = new();
    private readonly Dictionary<ulong, byte> _slotByGuest = new();

    public PartySlots(int maxGuests = MaxSupportedPlayers - 1)
    {
        MaxGuests = System.Math.Max(1, System.Math.Min(MaxSupportedPlayers - 1, maxGuests));
    }

    public int MaxGuests { get; }

    public int MaxPlayers => MaxGuests + 1;

    public int GuestCount => _guestBySlot.Count;

    public bool IsFull => _guestBySlot.Count >= MaxGuests;

    public IReadOnlyDictionary<byte, ulong> Guests => _guestBySlot;

    public static bool IsGuestSlot(int slot) => slot >= 1 && slot <= MaxSupportedPlayers - 1;

    public static int ClampPartySize(int requested) => System.Math.Max(2, System.Math.Min(MaxSupportedPlayers, requested));

    // Returns the slot already owned by the guest, or a new free guest slot; 0 when the party is full.
    public byte Assign(ulong guestId)
    {
        if (guestId == 0)
            return HostSlot;
        if (_slotByGuest.TryGetValue(guestId, out byte existing))
            return existing;
        for (byte slot = 1; slot <= MaxGuests; slot++)
        {
            if (!_guestBySlot.ContainsKey(slot))
            {
                _guestBySlot[slot] = guestId;
                _slotByGuest[guestId] = slot;
                return slot;
            }
        }
        return HostSlot;
    }

    // Force a guest into a specific host-assigned slot (mirrors MpSession's own slot choice).
    public bool AssignAt(ulong guestId, byte slot)
    {
        if (guestId == 0 || !IsGuestSlot(slot))
            return false;
        if (_slotByGuest.TryGetValue(guestId, out byte oldSlot))
            _guestBySlot.Remove(oldSlot);
        if (_guestBySlot.TryGetValue(slot, out ulong oldGuest) && oldGuest != guestId)
            _slotByGuest.Remove(oldGuest);
        _slotByGuest[guestId] = slot;
        _guestBySlot[slot] = guestId;
        return true;
    }

    public bool Release(ulong guestId)
    {
        if (!_slotByGuest.TryGetValue(guestId, out byte slot))
            return false;
        _slotByGuest.Remove(guestId);
        _guestBySlot.Remove(slot);
        return true;
    }

    public bool TryGetSlot(ulong guestId, out byte slot) => _slotByGuest.TryGetValue(guestId, out slot);

    public bool TryGetGuest(byte slot, out ulong guestId) => _guestBySlot.TryGetValue(slot, out guestId);

    // Slot whose owner is the given Steam id (host id maps to slot 0).
    public byte SlotFor(ulong steamId, ulong hostId)
    {
        if (steamId == hostId)
            return HostSlot;
        return _slotByGuest.TryGetValue(steamId, out byte slot) ? slot : (byte)HostSlot;
    }

    public void Clear()
    {
        _guestBySlot.Clear();
        _slotByGuest.Clear();
    }
}
