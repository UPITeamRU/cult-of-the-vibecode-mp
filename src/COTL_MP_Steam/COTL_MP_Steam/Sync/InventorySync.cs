using System;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class InventorySync
{
	private struct HostPickEntry
	{
		public uint Epoch;
		public int ItemType;
		public Vector3 Position;
		public float Time;
		public int Remaining;
	}

	private const float BackstopInterval = 5f;

	private const float FullResendSeconds = 30f;

	private const float HostPickTtlSeconds = 18f;

	private static readonly FieldInfo PickUpQuantityField = AccessTools.Field(typeof(PickUp), "quantity");

	private static readonly FieldInfo PickUpCollectedField = AccessTools.Field(typeof(PickUp), "Collected");

	private static readonly List<HostPickEntry> HostPickedLedger = new List<HostPickEntry>();

	internal static bool Applying;

	private static float _next;

	private static float _nextFull;

	private static ulong _lastHash;

	private static bool _dirty;

	private static string TypeName => typeof(InventoryItem.ITEM_TYPE).Name;

	internal static void MarkDirty()
	{
		_dirty = true;
	}

	internal static void ResendSoon(float seconds)
	{
		float b = Time.unscaledTime + seconds;
		_nextFull = Mathf.Min(_nextFull, b);
		_next = Mathf.Min(_next, b);
	}

	public static void Register()
	{
		MpSession.Register(MsgId.InventoryState, OnState);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			_lastHash = 0uL;
			_dirty = false;
			HostPickedLedger.Clear();
		};
	}

	internal static bool ShouldSyncPickup(PickUp pickup, out int quantity)
	{
		quantity = 0;
		if (pickup == null || !pickup.AddToInventory)
		{
			return false;
		}
		if (PickUpCollectedField != null && PickUpCollectedField.GetValue(pickup) is bool collected && collected)
		{
			return false;
		}
		InventoryItem.ITEM_TYPE type = pickup.type;
		if (type == InventoryItem.ITEM_TYPE.NONE ||
			type == InventoryItem.ITEM_TYPE.SOUL ||
			type == InventoryItem.ITEM_TYPE.BLACK_SOUL ||
			type == InventoryItem.ITEM_TYPE.DOCTRINE_STONE ||
			type == InventoryItem.ITEM_TYPE.CRYSTAL_DOCTRINE_STONE ||
			type == InventoryItem.ITEM_TYPE.RED_HEART ||
			type == InventoryItem.ITEM_TYPE.HALF_HEART ||
			type == InventoryItem.ITEM_TYPE.BLUE_HEART ||
			type == InventoryItem.ITEM_TYPE.HALF_BLUE_HEART ||
			type == InventoryItem.ITEM_TYPE.BLACK_HEART ||
			type == InventoryItem.ITEM_TYPE.FIRE_HEART ||
			type == InventoryItem.ITEM_TYPE.ICE_HEART)
		{
			return false;
		}
		int q = 1;
		if (PickUpQuantityField != null && PickUpQuantityField.GetValue(pickup) is int raw && raw > 0)
		{
			q = raw;
		}
		quantity = q;
		return true;
	}

	internal static void OnLocalPickMeUp(PickUp pickup)
	{
		if (!MpSession.Connected || InteractSync.Replaying || !ShouldSyncPickup(pickup, out int qty))
		{
			return;
		}
		Vector3 pos = pickup.transform.position;
		uint epoch = MpSession.RoomEpoch;
		if (MpSession.IsHost)
		{
			PruneHostPickedLedger(epoch);
			HostPickedLedger.Add(new HostPickEntry
			{
				Epoch = epoch,
				ItemType = (int)pickup.type,
				Position = pos,
				Time = Time.unscaledTime,
				Remaining = qty
			});
			return;
		}
		InteractSync.SendGuestAction(
			InteractSync.GuestActionOp.PickupLoot,
			(int)epoch,
			StructureBrain.TYPES.NONE,
			pos,
			(int)pickup.type,
			qty,
			(int)PlayerFarming.Location);
	}

	private static void PruneHostPickedLedger(uint currentEpoch)
	{
		float cutoff = Time.unscaledTime - HostPickTtlSeconds;
		for (int i = HostPickedLedger.Count - 1; i >= 0; i--)
		{
			if (HostPickedLedger[i].Epoch != currentEpoch || HostPickedLedger[i].Time < cutoff || HostPickedLedger[i].Remaining <= 0)
			{
				HostPickedLedger.RemoveAt(i);
			}
		}
	}

	internal static void HostApplyGuestPickup(uint clientEpoch, Vector3 pos, InventoryItem.ITEM_TYPE itemType, int qty, FollowerLocation clientLoc)
	{
		if (!MpSession.IsHost || !MpSession.Connected || itemType == InventoryItem.ITEM_TYPE.NONE || qty <= 0)
		{
			return;
		}
		// 1. If a matching uncollected PickUp exists on the ground on Host in the same room, consume IT directly (0% dupe).
		if (clientLoc == PlayerFarming.Location && PickUp.PickUps != null)
		{
			bool inDungeon = LocationManager.LocationIsDungeon(PlayerFarming.Location);
			PickUp best = null;
			float bestSq = float.MaxValue;
			for (int i = 0; i < PickUp.PickUps.Count; i++)
			{
				PickUp pu = PickUp.PickUps[i];
				if (pu == null || !pu.gameObject.activeInHierarchy || pu.type != itemType || !pu.AddToInventory)
				{
					continue;
				}
				if (PickUpCollectedField != null && PickUpCollectedField.GetValue(pu) is bool col && col)
				{
					continue;
				}
				float maxR = (inDungeon && pu.MagnetToPlayer) ? 16f : 6f;
				float sq = (pu.transform.position - pos).sqrMagnitude;
				if (sq <= maxR * maxR && sq < bestSq)
				{
					bestSq = sq;
					best = pu;
				}
			}
			if (best != null)
			{
				best.PickMeUp();
				MarkDirty();
				Diagnostics.Count("guest-pickup-matched");
				return;
			}
		}

		// 2. Deduplicate 1-to-1 against items Host already picked up near the same spot in the same room epoch
		//    (prevents double-collecting shared enemy/chest drops while ALWAYS crediting guest-broken flowers/props).
		PruneHostPickedLedger(MpSession.RoomEpoch);
		if (clientEpoch == MpSession.RoomEpoch)
		{
			float dedupRadius = (itemType == InventoryItem.ITEM_TYPE.BLACK_GOLD || itemType == InventoryItem.ITEM_TYPE.BONE) ? 7.5f : 4.5f;
			float dedupSq = dedupRadius * dedupRadius;
			int bestIdx = -1;
			float bestDist = dedupSq;
			for (int i = 0; i < HostPickedLedger.Count; i++)
			{
				HostPickEntry e = HostPickedLedger[i];
				if (e.ItemType == (int)itemType && e.Remaining > 0)
				{
					float d = (e.Position - pos).sqrMagnitude;
					if (d < bestDist)
					{
						bestDist = d;
						bestIdx = i;
					}
				}
			}
			if (bestIdx >= 0)
			{
				HostPickEntry e = HostPickedLedger[bestIdx];
				int absorbed = Math.Min(e.Remaining, qty);
				e.Remaining -= absorbed;
				HostPickedLedger[bestIdx] = e;
				qty -= absorbed;
				if (qty <= 0)
				{
					Diagnostics.Count("guest-pickup-deduped");
					return;
				}
			}
		}

		// 3. Credit unique guest-gathered resource (flowers, grass, crops, crates, stones, etc.) to shared inventory!
		Inventory.AddItem((int)itemType, qty, ForceNormalInventory: false);
		MarkDirty();
		Diagnostics.Count("guest-pickup-credited", qty);
	}

	private static void Tick()
	{
		if (!MpSession.IsHost || !MpSession.Connected || (!_dirty && Time.unscaledTime < _next))
		{
			return;
		}
		_dirty = false;
		_next = Time.unscaledTime + 5f;
		DataManager instance = DataManager.Instance;
		if (instance?.items == null)
		{
			return;
		}
		List<InventoryItem> items = instance.items;
		ulong num = 14695981039346656037uL;
		foreach (InventoryItem item in items)
		{
			if (item != null)
			{
				num = (num ^ (uint)item.type) * 1099511628211L;
				num = (num ^ (uint)item.quantity) * 1099511628211L;
				num = (num ^ (uint)item.QuantityReserved) * 1099511628211L;
			}
		}
		num = (num ^ (uint)instance.Souls) * 1099511628211L;
		bool flag = Time.unscaledTime >= _nextFull;
		if (num == _lastHash && !flag)
		{
			return;
		}
		_lastHash = num;
		if (flag)
		{
			_nextFull = Time.unscaledTime + 30f;
			Diagnostics.Count("inventory-full");
		}
		int souls = instance.Souls;
		MpSession.Send(MsgId.InventoryState, (NetWriter w) =>
		{
			w.WriteUShort((ushort)Mathf.Min(items.Count, 65535));
			for (int i = 0; i < items.Count && i < 65535; i++)
			{
				InventoryItem inventoryItem = items[i];
				w.WriteInt(inventoryItem?.type ?? 0);
				w.WriteInt(inventoryItem?.quantity ?? 0);
				w.WriteInt(inventoryItem?.QuantityReserved ?? 0);
			}
			w.WriteInt(souls);
		}, reliable: true);
	}

	private static void OnState(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		Dictionary<int, (int, int)> dictionary = new Dictionary<int, (int, int)>(num);
		for (int i = 0; i < num; i++)
		{
			int key = ApiParity.FromWire(TypeName, reader.ReadInt());
			int item = reader.ReadInt();
			int item2 = reader.ReadInt();
			dictionary[key] = (item, item2);
		}
		int num2 = reader.ReadInt();
		if (!MpSession.IsClient || !MpSession.Connected)
		{
			return;
		}
		DataManager instance = DataManager.Instance;
		if (instance?.items == null)
		{
			return;
		}
		Applying = true;
		int num3 = 0;
		try
		{
			List<InventoryItem> items = instance.items;
			for (int num4 = items.Count - 1; num4 >= 0; num4--)
			{
				InventoryItem inventoryItem = items[num4];
				(int, int) value;
				if (inventoryItem == null)
				{
					items.RemoveAt(num4);
				}
				else if (dictionary.TryGetValue(inventoryItem.type, out value))
				{
					if (inventoryItem.quantity != value.Item1 || inventoryItem.QuantityReserved != value.Item2)
					{
						num3++;
					}
					(inventoryItem.quantity, inventoryItem.QuantityReserved) = value;
					dictionary.Remove(inventoryItem.type);
				}
				else
				{
					items.RemoveAt(num4);
					num3++;
				}
			}
			foreach (KeyValuePair<int, (int, int)> item3 in dictionary)
			{
				if (item3.Value.Item1 > 0)
				{
					InventoryItem inventoryItem2 = new InventoryItem();
					inventoryItem2.Init(item3.Key, item3.Value.Item1);
					inventoryItem2.QuantityReserved = item3.Value.Item2;
					items.Add(inventoryItem2);
					num3++;
				}
			}
			if (instance.Souls != num2)
			{
				instance.Souls = num2;
				num3++;
			}
			if (num3 > 0)
			{
				Inventory.OnInventoryUpdated?.Invoke();
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("applying inventory: " + ex.Message);
		}
		finally
		{
			Applying = false;
		}
	}
}
