using System.Collections.Generic;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

// Keeps the host's party roster (which guest sits in which slot) and tells every guest about it,
// and exposes the slot mapping used by the 3-4 player puppet sync.
internal static class PartySync
{
	private static readonly PartySlots _slots = new PartySlots(PartySlots.MaxSupportedPlayers - 1);
	private static readonly string[] Names = new string[PartySlots.MaxSupportedPlayers];

	internal static string NameFor(int slot)
	{
		if (slot == Slots.LocalIndex) return MpSession.LocalPersonaName();
		if (MpSession.IsClient && slot == 0) return MpSession.PeerName;
		if (MpSession.IsHost)
		{
			foreach (RemotePeer peer in MpSession.Peers)
				if (peer.Joined && peer.Slot == slot) return peer.Name;
		}
		return (uint)slot < Names.Length ? Names[slot] : null;
	}
	private static PartyLayout _layout = new PartyLayout(isClient: false, localSlot: 0);

	internal static PartySlots Table => _slots;

	internal static PartyLayout Layout => _layout;

	public static int MaxGuests => _slots.MaxGuests;

	public static void Register()
	{
		MpSession.Register(MsgId.PartyRoster, OnRoster);
		MpSession.OnStopped += Reset;
		MpSession.OnPeerLeft += OnPeerLeft;
	}

	private static void Reset()
	{
		System.Array.Clear(Names, 0, Names.Length);
		_slots.Clear();
		_layout = new PartyLayout(MpSession.IsClient, 0);
	}

	private static void OnPeerLeft(RemotePeer peer)
	{
		if (MpSession.IsHost && peer != null)
		{
			_slots.Release(peer.SteamId.m_SteamID);
			BroadcastRoster();
		}
	}

	// Host: remember the slot MpSession gave the freshly joined guest and push the roster to everyone.
	public static byte HostRegister(RemotePeer peer, byte slot)
	{
		if (peer == null)
		{
			return 0;
		}
		// Mirror the session's own slot choice into the party table.
		byte assigned = _slots.Assign(peer.SteamId.m_SteamID);
		if (assigned == 0 || assigned != slot)
		{
			// Slot table drifted from MpSession's PeerList: rebuild it from the live peer list.
			_slots.Clear();
			foreach (RemotePeer p in MpSession.Peers)
			{
				if (p != null && p.Joined && p.Slot != 0)
				{
					_slots.AssignAt(p.SteamId.m_SteamID, p.Slot);
				}
			}
			_slots.AssignAt(peer.SteamId.m_SteamID, slot);
		}
		peer.Slot = slot;
		BroadcastRoster();
		return slot;
	}

	public static void HostUnregister(RemotePeer peer)
	{
		if (peer != null && MpSession.IsHost)
		{
			_slots.Release(peer.SteamId.m_SteamID);
		}
	}

	public static void BroadcastRoster()
	{
		if (!MpSession.IsHost || !MpSession.Connected)
		{
			return;
		}
		// The host's own layout is identity; rebuild only for bookkeeping.
		_layout = new PartyLayout(isClient: false, localSlot: 0);
		List<(byte slot, string name)> entries = new List<(byte slot, string name)>();
		foreach (KeyValuePair<byte, ulong> guest in _slots.Guests)
		{
			RemotePeer peer = MpSession.FindPeer(new Steamworks.CSteamID(guest.Value));
			entries.Add((guest.Key, peer != null ? peer.Name : ""));
		}
		entries.Sort((a, b) => a.slot.CompareTo(b.slot));
		MpSession.Send(MsgId.PartyRoster, (NetWriter w) =>
		{
			w.WriteUInt(MpSession.RoomEpoch);
			w.WriteByte((byte)entries.Count);
			foreach ((byte slot, string name) in entries)
			{
				w.WriteByte(slot);
				w.WriteString(name ?? "");
			}
		}, reliable: true);
	}

	private static void OnRoster(NetReader reader)
	{
		if (!MpSession.IsClient) return;
		uint epoch = reader.ReadUInt();
		byte count = reader.ReadByte();
		if (count >= Names.Length) return;
		var names = new string[Names.Length];
		List<int> guestSlots = new List<int>(count);
		for (int i = 0; i < count; i++)
		{
			byte slot = reader.ReadByte();
			if (slot == 0 || slot >= Names.Length || names[slot] != null) return;
			names[slot] = reader.ReadString();
			guestSlots.Add(slot);
		}
		names.CopyTo(Names, 0);
		_layout = new PartyLayout(isClient: true, MpSession.LocalSlot, guestSlots);
		MpLog.Info($"party roster: {count} guest(s), slots [{string.Join(",", guestSlots)}], local slot {MpSession.LocalSlot}");
		// A guest's extra puppets (other guests) are spawned on demand once the roster is known.
		if (Slots.InPlayableScene)
		{
			Slots.EnsureRemoteSlot();
		}
	}

	// Called on the client right after Welcome so the host keeps it in the roster table.
	public static void ClientJoined(byte slot)
	{
		// Local layout is built when PartyRoster arrives; nothing else to do on the client side.
		_ = slot;
	}
}
