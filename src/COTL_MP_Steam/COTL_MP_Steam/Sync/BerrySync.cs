using System.Collections.Generic;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

// The local pickup animation owns the hold/cancel timing. Only the host
// advances the bush, invokes its harvest callback and rolls the rewards.
internal static class BerrySync
{
	private static RoomActionSequence _requests = new();
	private static uint _sequence;
	private static Interaction_Berries _active;

	internal static void Register()
	{
		MpSession.Register(MsgId.BerryProgress, Receive);
		MpSession.OnStopped += () =>
		{
			_active = null;
			_sequence = 0;
			_requests = new();
		};
	}

	// CropController creates a temporary bush with save=false. Address it
	// through its persistent parent plot. Wild bushes have their own key.
	private static StructuresData Target(Interaction_Berries bush, out int seed)
	{
		seed = 0;
		FarmPlot plot = bush.GetComponentInParent<FarmPlot>();
		if (plot == null)
			return bush.StructureInfo;
		if (plot.Structure == null || !(plot.Structure.Brain is Structures_FarmerPlot brain))
			return null;
		seed = brain.GetPlantedSeed()?.type ?? 0;
		return seed > 0 ? brain.Data : null;
	}

	internal static bool BeforeRummage(Interaction_Berries bush)
	{
		if (!MpSession.Connected || !MpSession.IsClient || PlayerFarming.Location != FollowerLocation.Base)
			return true;
		if (bush == null || bush.StructureBrain == null || Slots.Local == null ||
			!bush.activatingPlayers.Contains(Slots.Local) || MMTransition.IsPlaying)
			return false;
		_active = bush;
		var data = Target(bush, out int seed);
		if (data == null || data.Destroyed || bush.StructureBrain.BerryPicked)
		{
			StopPicking(bush);
			return false;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.PickBerries, data.ID, data.Type, data.Position,
			(int)MpSession.RoomEpoch, (int)++_sequence, seed);
		AudioManager.Instance.PlayOneShot("event:/material/footstep_bush", bush.transform.position);
		return false;
	}

	private static Interaction_Berries Find(int id, Vector3 pos, int seed)
	{
		Interaction_Berries match = null;
		float best = 0.45f * 0.45f;
		foreach (var bush in Interaction_Berries.Berries)
		{
			if (bush == null || !bush.isActiveAndEnabled || bush.StructureBrain?.Data == null ||
				bush.StructureBrain.Data.Destroyed)
				continue;
			var data = Target(bush, out int actualSeed);
			if (data == null || data.Destroyed || data.Location != FollowerLocation.Base || actualSeed != seed)
				continue;
			float distance = ((Vector2)(data.Position - pos)).sqrMagnitude;
			if (!(distance <= 0.45f * 0.45f))
				continue;
			if (id == data.ID)
				return bush;
			if (distance < best)
			{
				match = bush;
				best = distance;
			}
		}
		return match;
	}

	internal static bool Harvest(int id, StructureBrain.TYPES type, Vector3 pos, uint epoch, uint sequence, int seed)
	{
		if (!MpSession.IsHost || !_requests.Accept(MpSession.RoomEpoch, epoch, sequence) ||
			PlayerFarming.Location != FollowerLocation.Base || MMTransition.IsPlaying || Slots.Remote == null)
			return false;
		var bush = Find(id, pos, seed);
		FarmPlot plot = seed > 0 ? FarmSync.Find(id, pos) : null;
		if (bush == null || Target(bush, out _)?.Type != type ||
			(seed > 0 && (plot == null || !plot.StructureBrain.CanPickCrop() || bush.GetComponentInParent<FarmPlot>() != plot)) ||
			!(Vector2.Distance(bush.transform.position, Slots.Remote.transform.position) <= 6f))
		{
			if (seed > 0 && plot != null)
				FarmSync.PushSoon(plot.StructureBrain);
			return false;
		}
		Structures_BerryBush brain = bush.StructureBrain;
		if (brain.BerryPicked || bush.harvested)
			return false;
		float step = bush.BerryPickingIncrements;
		bool final = brain.Data.Progress + step >= brain.Data.ProgressTarget;
		// Roll before the vanilla callback clears fertilizer. Never spawn a
		// second set of pickups on either peer for this guest harvest.
		List<InventoryItem.ITEM_TYPE> rewards = final && !brain.Data.Withered ? brain.GetBerries() : null;
		if (!bush.Activating)
			bush.playerFarming = Slots.Remote;
		brain.PickBerries(step, dropLoot: false);
		if (!final)
			return true;
		if (plot != null)
		{
			if (plot.StructureBrain.HasPlantedSeed())
				plot.Harvested();
			FarmSync.PushSoon(plot.StructureBrain);
		}
		if (rewards != null)
			foreach (var item in rewards)
				Inventory.AddItem((int)item, 1);
		InventorySync.MarkDirty();
		return true;
	}

	// Runs on the native progress event, before PickedBerries removes
	// the temporary structure. Also covers host-initiated harvests.
	internal static void Share(Interaction_Berries bush)
	{
		if (!MpSession.IsHost || !MpSession.Connected || PlayerFarming.Location != FollowerLocation.Base ||
			bush == null || bush.StructureBrain?.Data == null)
			return;
		var data = Target(bush, out int seed);
		if (data == null)
			return;
		var stock = bush.StructureBrain.Data;
		MpSession.Send(MsgId.BerryProgress, w =>
		{
			w.WriteUInt(MpSession.RoomEpoch);
			w.WriteInt(data.ID);
			w.WriteVector3(data.Position);
			w.WriteInt(seed);
			w.WriteFloat(stock.Progress);
			w.WriteFloat(stock.ProgressTarget);
		}, reliable: true);
	}

	private static void Receive(NetReader reader)
	{
		if (!MpSession.IsClient || PlayerFarming.Location != FollowerLocation.Base ||
			MMTransition.IsPlaying || SaveHandoff.Receiving || reader.ReadUInt() != MpSession.RoomEpoch)
			return;
		int id = reader.ReadInt();
		Vector3 pos = reader.ReadVector3();
		int seed = reader.ReadInt();
		float progress = reader.ReadFloat(), target = reader.ReadFloat();
		var bush = Find(id, pos, seed);
		if (bush == null || !(target > 0f) || !(progress >= 0f))
			return;
		var brain = bush.StructureBrain;
		brain.Data.ProgressTarget = target;
		brain.Data.Progress = progress;
		brain.OnTreeProgressChanged?.Invoke();
		if (!brain.BerryPicked)
			return;
		StopPicking(bush);
		// FarmPlot and StructureRemoved handle the other two kinds of removal.
		if (seed == 0 && brain.Data.CanRegrow && !bush.harvested)
			bush.PickedBerries(false);
	}

	internal static void Refused(int id, Vector3 pos, int seed)
	{
		if (_active != null && Find(id, pos, seed) == _active)
			StopPicking(_active);
	}

	internal static void StopPicking(Interaction_Berries bush)
	{
		if (bush == null || !MpSession.IsClient || PlayerFarming.Location != FollowerLocation.Base)
			return;
		if (_active == bush)
			_active = null;
		PlayerFarming local = Slots.Local;
		if (local == null || !bush.activatingPlayers.Contains(local))
			return;
		int index = PlayerFarming.players.IndexOf(local);
		if (index >= 0 && index < bush.buttonDown.Length)
			bush.buttonDown[index] = false;
		if (bush.StructureBrain != null)
			bush.EndPicking(local);
	}
}
