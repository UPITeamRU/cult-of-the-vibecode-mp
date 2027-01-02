using System;
using System.Collections;
using System.Collections.Generic;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using HarmonyLib;
using UnityEngine;
using Item = InventoryItem.ITEM_TYPE;

namespace COTL_MP_Steam.Sync;

// Guest catches are independent rolls, even if the host caught the same
// species at the same spot. Never deduplicate them against ground pickups.
[HarmonyPatch]
internal static class FishingCatchSync
{
	private static List<(Item type, int quantity)> _capture;
	private static uint _sequence;
	private static readonly Dictionary<byte, RoomActionSequence> _requestsBySlot = new();

	internal static void Register()
	{
		MpSession.Register(MsgId.FishingCatch, (RemotePeer peer, NetReader reader) => Receive(peer, reader));
		MpSession.OnStopped += () =>
		{
			_sequence = 0;
			_requestsBySlot.Clear();
			_capture = null;
		};
	}

	private static bool IsFish(Item item) => item is Item.FISH or Item.FISH_SMALL or Item.FISH_BIG or
		Item.FISH_CRAB or Item.FISH_LOBSTER or Item.FISH_OCTOPUS or Item.FISH_SQUID or Item.FISH_SWORDFISH or
		Item.FISH_BLOWFISH or Item.FISH_COD or Item.FISH_CATFISH or Item.FISH_PIKE;

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_Fishing), "FishCaughtIE")]
	private static void WatchCatch(Interaction_Fishing __instance, int playerIndex, ref IEnumerator __result)
	{
		if (MpSession.Connected && MpSession.IsClient && playerIndex >= 0 &&
			playerIndex < PlayerFarming.players.Count && PlayerFarming.players[playerIndex] == Slots.Local)
			__result = CaptureRewards(__result, __instance, MpSession.RoomEpoch);
	}

	// The coroutine decides the actual type and quantity AFTER the catch
	// animation (shore quest, duplicate relic conversion, ritual bonuses).
	// Scope the hook to a MoveNext, never across frames or unrelated drops.
	private static IEnumerator CaptureRewards(IEnumerator routine, Interaction_Fishing spot, uint epoch)
	{
		var items = new List<(Item type, int quantity)>(3);
		bool sent = false;
		using (routine as IDisposable)
		{
			while (true)
			{
				var previous = _capture;
				bool active = MpSession.IsClient && MpSession.Connected && epoch == MpSession.RoomEpoch;
				bool collecting = !sent && active;
				var data = active ? DataManager.Instance : null;
				int before = data?.FishCaughtTotal ?? 0;
				_capture = collecting ? items : null;
				bool more;
				try { more = routine.MoveNext(); }
				finally { _capture = previous; }
				// The final MoveNext increments the native counter a second
				// after the reward. A host snapshot may already include it.
				if (!more && data != null && data.FishCaughtTotal == before + 1)
					data.FishCaughtTotal = before;
				if (collecting && (items.Count != 0 || !more))
				{
					sent = true;
					uint sequence = ++_sequence;
					byte senderSlot = MpSession.LocalSlot;
					MpSession.Send(MsgId.FishingCatch, w =>
					{
						w.WriteByte(senderSlot);
						w.WriteUInt(epoch);
						w.WriteUInt(sequence);
						w.WriteVector3(spot.transform.position);
						w.WriteByte((byte)items.Count);
						foreach (var reward in items)
						{
							w.WriteInt((int)reward.type);
							w.WriteInt(reward.quantity);
						}
					}, reliable: true);
					foreach (var reward in items)
						ResourceCustomTarget.Create(Slots.Local.gameObject, spot.transform.position, reward.type, null);
				}
				if (!more)
					yield break;
				yield return routine.Current;
			}
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(InventoryItem), "Spawn", new Type[] {
		typeof(Item), typeof(int), typeof(Vector3), typeof(float), typeof(Action<PickUp>) })]
	private static bool CaptureFish(Item type, int quantity, Action<PickUp> result)
	{
		if (_capture == null || result != null || !IsFish(type) || quantity <= 0)
			return true;
		_capture.Add((type, quantity));
		return false;
	}

	private static void Receive(RemotePeer peer, NetReader reader)
	{
		if (!MpSession.IsHost || !MpSession.Connected || DataManager.Instance == null)
			return;
		byte senderSlot = reader.ReadByte();
		uint epoch = reader.ReadUInt(), sequence = reader.ReadUInt();
		Vector3 position = reader.ReadVector3();
		int count = reader.ReadByte();
		// Any guest at the spot may report a catch: the sender is the peer the message came from.
		PlayerFarming catcher = Slots.ForSlot(senderSlot) ?? Slots.Remote;
		var spot = Interaction_Fishing.Instance;
		if (spot == null || catcher == null || !(Vector2.Distance(spot.transform.position, position) <= 1f) ||
			!(Vector2.Distance(catcher.transform.position, position) <= 8f) ||
			count > (FollowerBrainStats.IsFishing ? 3 : 1) || reader.Remaining != count * 8)
			return;
		int max = 2;
		foreach (var fish in spot.fishTypes)
			if (fish != null && fish.Quantity > max)
				max = fish.Quantity;
		var rewards = new (Item type, int quantity)[count];
		for (int i = 0; i < count; i++)
		{
			var type = (Item)reader.ReadInt();
			int quantity = reader.ReadInt();
			if (!IsFish(type) || quantity < 1 || quantity > (i == 0 ? max : 1))
				return;
			rewards[i] = (type, quantity);
		}
		if (!GetRequests(senderSlot).Accept(MpSession.RoomEpoch, epoch, sequence))
			return;
		var data = DataManager.Instance;
		foreach (var reward in rewards)
		{
			Inventory.AddItem((int)reward.type, reward.quantity);
			if (data.FishCaught != null && !data.FishCaught.Contains(reward.type))
				data.FishCaught.Add(reward.type);
		}
		data.FishCaughtTotal++;
		InventorySync.MarkDirty();
		ProgressSync.PushSoon();
		MpLog.Info($"guest fishing catch {sequence} from slot {senderSlot} credited ({count} fish stacks)");
	}

	private static RoomActionSequence GetRequests(byte slot)
	{
		if (!_requestsBySlot.TryGetValue(slot, out RoomActionSequence seq))
		{
			seq = new RoomActionSequence();
			_requestsBySlot[slot] = seq;
		}
		return seq;
	}
}
