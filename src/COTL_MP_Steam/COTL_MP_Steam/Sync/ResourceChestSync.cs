using System.Collections.Generic;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Session;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class ResourceChestSync
{
	private static readonly Dictionary<RemotePeer, RoomActionSequence> Requests = new();

	internal static void Forget(RemotePeer peer) => Requests.Remove(peer);
	private static uint _sequence;
	private static Interaction _target;
	private static uint _epoch;
	private static float _started, _next, _timeout;
	private static ushort? _pending;

	internal static bool Handles(Interaction interaction) =>
		interaction is Interaction_OfferingShrine || interaction is LumberjackStation || interaction is Interaction_CollectResourceChest || interaction is Interaction_CollectedResources;

	internal static void Reset()
	{
		_target = null;
		_pending = null;
		_sequence = 0;
		Requests.Clear();
	}

	internal static void Begin(Interaction target)
	{
		if (_pending.HasValue && Time.unscaledTime < _timeout && _epoch == MpSession.RoomEpoch)
			return;
		_target = target;
		_epoch = MpSession.RoomEpoch;
		_started = Time.time;
		Request();
	}

	internal static void Tick()
	{
		if (_target == null || !MpSession.IsClient || !MpSession.Connected)
			return;
		if (_epoch != MpSession.RoomEpoch || MMTransition.IsPlaying || !_target.isActiveAndEnabled || Slots.Local == null)
		{
			_target = null;
			_pending = null;
			return;
		}
		if (_pending.HasValue && Time.unscaledTime < _timeout)
			return;
		_pending = null;
		float distance = _target is LumberjackStation lumber ? lumber.DistanceToTriggerDeposits :
			_target is Interaction_CollectResourceChest station ? station.DistanceToTriggerDeposits : 0f;
		if (distance <= 0f ||
			!InputManager.Gameplay.GetInteractButtonHeld(Slots.Local) ||
			Vector3.Distance(_target.transform.position, Slots.Local.transform.position) > distance)
		{
			_target = null;
			return;
		}
		if (Time.time >= _next)
			Request();
	}

	private static void Request()
	{
		StructuresData data = _target switch
		{
			Interaction_OfferingShrine shrine => shrine.Structure?.Structure_Info,
			LumberjackStation lumber => lumber.Structure?.Structure_Info,
			Interaction_CollectResourceChest station => station.Structure?.Structure_Info,
			Interaction_CollectedResources common => common.structure?.Structure_Info,
			_ => null
		};
		if (data?.Inventory == null || data.Inventory.Count == 0 || MMTransition.IsPlaying)
		{
			_target = null;
			_pending = null;
			return;
		}
		_next = Time.time + 0.1f;
		_timeout = Time.unscaledTime + 3f;
		_pending = InteractSync.SendGuestAction(InteractSync.GuestActionOp.CollectResources, data.ID, data.Type,
			data.Position, (int)_epoch, (int)++_sequence, Time.time - _started >= (_target is LumberjackStation ? 2f : 4f) ? 1 : 0);
	}

	// The guest never supplies reward types or quantities. Read only the live
	// host stock, without sampling the host's interact button.
	internal static bool Collect(RemotePeer peer, int id, StructureBrain.TYPES type, Vector3 pos, uint epoch, uint sequence,
		bool held, out int item, out int quantity)
	{
		item = quantity = 0;
		PlayerFarming remote = Slots.ForSlot(peer.Slot);
		if (!Requests.TryGetValue(peer, out var requests))
			Requests[peer] = requests = new RoomActionSequence();
		if (!requests.Accept(MpSession.RoomEpoch, epoch, sequence) || remote == null || MMTransition.IsPlaying)
			return false;
		StructureBrain brain = StructureSync.FindBrain(id, type, pos, false, 0.45f);
		StructuresData data = brain?.Data;
		if (data?.Inventory == null || data.Destroyed || data.Location != PlayerFarming.Location ||
			data.Type != type || !((data.Position - pos).sqrMagnitude <= 0.25f))
			return false;

		if (brain is Structures_OfferingShrine)
		{
			var shrine = Interaction_OfferingShrine.Shrines.Find(
				c => c != null && c.isActiveAndEnabled && c.Structure?.Brain == brain);
			if (shrine == null || !(Vector2.Distance(shrine.transform.position, remote.transform.position) <= shrine.ActivateDistance + 1.5f))
				return false;
			// The statue has one offering. Only the host consumes it, even if two players hold interact.
			if (data.Inventory.Count > 0 && data.Inventory[0] is InventoryItem reward && reward.quantity > 0)
			{
				quantity = reward.quantity;
				item = ApiParity.ToWire(typeof(InventoryItem.ITEM_TYPE).Name, reward.type);
				data.Inventory.Clear();
				data.LastPrayTime = TimeManager.TotalElapsedGameTime;
				Inventory.AddItem(reward.type, quantity);
				InventorySync.MarkDirty();
			}
			shrine.ShowItem();
			StructureDataSync.ForcePush(brain);
			return quantity > 0;
		}

		LumberjackStation lumber = LumberjackStation.LumberjackStations.Find(
			c => c != null && c.isActiveAndEnabled && c.Structure?.Brain == brain);
		Interaction_CollectResourceChest station = Interaction_CollectResourceChest.Chests.Find(
			c => c != null && c.isActiveAndEnabled && c.Structure?.Brain == brain);
		Interaction_CollectedResources common = null;
		if (station == null && brain is Structures_CollectedResourceChest)
		{
			foreach (Interaction_CollectedResources c in Object.FindObjectsOfType<Interaction_CollectedResources>())
				if (c.isActiveAndEnabled && c.structure?.Brain == brain) { common = c; break; }
		}
		Interaction chest = (Interaction)lumber ?? (Interaction)station ?? common;
		if (chest == null || Vector2.Distance(chest.transform.position, remote.transform.position) >
			(lumber != null ? lumber.DistanceToTriggerDeposits : station != null ? station.DistanceToTriggerDeposits : 6f) + 0.75f)
			return false;
		if (data.Inventory.Count == 0 || (lumber != null ? lumber.Activating : station != null ? station.Activating : common.Activating))
		{
			StructureDataSync.ForcePush(brain);
			return false;
		}

		int stacks = common != null || held ? data.Inventory.Count : 1;
		for (int i = 0; i < stacks; i++)
		{
			InventoryItem stack = data.Inventory[0];
			if (stack == null || (lumber == null && stack.quantity <= 0))
				break;
			// LumberjackStation (including mines) stores one resource per entry.
			int amount = lumber != null ? 1 : stack.quantity;
			data.Inventory.RemoveAt(0);
			Inventory.AddItem(stack.type, amount);
			if (i == 0)
			{
				item = ApiParity.ToWire(typeof(InventoryItem.ITEM_TYPE).Name, stack.type);
				quantity = amount;
			}
			if (station != null && stack.type == 231)
				ObjectiveManager.CompleteCustomObjective(Objectives.CustomQuestTypes.RefineChargedRostone);
		}
		InventorySync.MarkDirty();
		StructureDataSync.ForcePush(brain);
		brain.OnItemRemoved?.Invoke();
		if (common != null)
			common.UpdateImage();
		if (lumber != null && data.Inventory.Count == 0 && data.Exhausted)
			lumber.ExhaustedCheck();
		else if (station != null && data.Inventory.Count == 0 && data.Exhausted)
			brain.Remove();
		return quantity > 0;
	}

	internal static void OnResult(ushort request, bool paid, int item, int count)
	{
		if (request != _pending)
			return;
		_pending = null;
		if (!paid || _epoch != MpSession.RoomEpoch || _target == null || Slots.Local == null)
		{
			_target = null;
			return;
		}
		// Visual feedback only. InventoryState and StructureData are authoritative.
		var type = (InventoryItem.ITEM_TYPE)ApiParity.FromWire(typeof(InventoryItem.ITEM_TYPE).Name, item);
		for (int i = 0; i < Mathf.Min(5, count); i++)
			ResourceCustomTarget.Create(Slots.Local.gameObject, _target.transform.position, type, null);
		AudioManager.Instance.PlayOneShot("event:/chests/chest_item_spawn", _target.transform.position);
	}
}
