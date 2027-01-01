using System.Collections.Generic;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class FarmSync
{
	private const float Interval = 0.5f;

	private const float FullResendSeconds = 30f;

	private const float MatchRadius = 0.45f;

	private const int Batch = 24;

	private static readonly Dictionary<int, ulong> LastHash = new Dictionary<int, ulong>();

	private static float _next;

	private static float _nextFull;
	private static uint? _requestedEpoch;
	private static float _allowRequestAt;

	private static readonly PendingSeedDebit SeedDebit = new();

	internal static void ExpectSeedDebit(int seed)
	{
		SeedDebit.Expect(Time.frameCount, seed);
	}

	internal static bool ConsumeSeedDebit(int type, int quantity, int reserved)
	{
		return SeedDebit.Consume(Time.frameCount, type, quantity, reserved);
	}

	internal static void PushSoon(Structures_FarmerPlot plot = null)
	{
		// A rejected request can mean the guest lost the last change.
		// Resend even if the host's copy has not changed since then.
		if (plot?.Data != null)
			LastHash.Remove(plot.Data.ID);
		else
			_nextFull = 0f;
		_next = 0f;
	}

	private static bool InSyncedLocation
	{
		get
		{
			FollowerLocation loc = PlayerFarming.Location;
			return loc == FollowerLocation.Base || loc == FollowerLocation.Church || loc == FollowerLocation.DoorRoom || loc == FollowerLocation.DLC_ShrineRoom;
		}
	}

	internal static void ResetForSave()
	{
		LastHash.Clear();
		SeedDebit.Clear();
		_requestedEpoch = null;
		_allowRequestAt = 0f;
		_next = 0f;
		_nextFull = 0f;
	}

	public static void Register()
	{
		MpSession.Register(MsgId.FarmPlot, OnPlots);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += ResetForSave;
	}

	private static ulong Hash(StructuresData data)
	{
		ulong hash = 14695981039346656037uL;
		Mix(Mathf.RoundToInt(data.GrowthStage * 1000f));
		Mix(data.RemainingHarvests);
		Mix(data.WateredCount);
		Mix(data.Watered ? 1 : 0);
		Mix(data.Withered ? 1 : 0);
		Mix(data.HasBird ? 1 : 0);
		Mix(PlotFlags(data));
		List<InventoryItem> inventory = data.Inventory;
		Mix(inventory?.Count ?? 0);
		if (inventory == null)
		{
			return hash;
		}
		foreach (InventoryItem item in inventory)
		{
			if (item != null)
			{
				Mix(item.type);
				Mix(item.quantity);
			}
		}
		return hash;
		void Mix(long value)
		{
			for (int i = 0; i < 8; i++)
			{
				hash ^= (byte)(value >> i * 8);
				hash *= 1099511628211uL;
			}
		}
	}

	private static byte PlotFlags(StructuresData data) =>
		(byte)((data.DefrostedCrop ? 1 : 0) | (data.BenefitedFromFertilizer ? 2 : 0));

	private static void Tick()
	{
		if (MpSession.IsClient && MpSession.Connected)
		{
			// The first batch often arrives while the save is still loading.
			// Ask once when the new base is ready, including after a dungeon.
			if (SaveHandoff.Receiving || SceneSync.HasPending || MMTransition.IsPlaying ||
				!Slots.InPlayableScene || Slots.Local == null || PlayerFarming.Location != FollowerLocation.Base ||
				FarmPlot.FarmPlots == null || FarmPlot.FarmPlots.Count == 0)
			{
				_requestedEpoch = null;
				return;
			}
			if (_requestedEpoch != MpSession.RoomEpoch)
			{
				_requestedEpoch = MpSession.RoomEpoch;
				MpSession.Send(MsgId.FarmPlot, w =>
				{
					w.WriteByte(0);
					w.WriteUInt(MpSession.RoomEpoch);
				}, reliable: true);
			}
			return;
		}
		if (!MpSession.IsHost || !MpSession.Connected || !InSyncedLocation || Time.unscaledTime < _next)
		{
			return;
		}
		_next = Time.unscaledTime + Interval;
		List<FarmPlot> farmPlots = FarmPlot.FarmPlots;
		if (farmPlots == null || farmPlots.Count == 0)
		{
			return;
		}
		bool flag = Time.unscaledTime >= _nextFull;
		if (flag)
		{
			_nextFull = Time.unscaledTime + FullResendSeconds;
			Diagnostics.Count("farm-full");
		}
		List<FarmPlot> list = new List<FarmPlot>();
		foreach (FarmPlot item in farmPlots)
		{
			if (item != null && item.Structure != null && item.StructureInfo != null && !item.StructureInfo.Destroyed)
			{
				StructuresData structureInfo = item.StructureInfo;
				ulong num = Hash(structureInfo);
				if (flag || !LastHash.TryGetValue(structureInfo.ID, out var value) || value != num)
				{
					LastHash[structureInfo.ID] = num;
					list.Add(item);
				}
			}
		}
		if (list.Count == 0)
		{
			return;
		}
		for (int i = 0; i < list.Count; i += Batch)
		{
			List<FarmPlot> slice = list.GetRange(i, Mathf.Min(Batch, list.Count - i));
			MpSession.Send(MsgId.FarmPlot, (NetWriter w) =>
			{
				w.WriteByte((byte)slice.Count);
				foreach (FarmPlot item2 in slice)
				{
					Write(w, item2.StructureInfo);
				}
				// Append metadata after the original protocol 49 records.
				w.WriteUInt(MpSession.RoomEpoch);
				foreach (FarmPlot plot in slice)
					w.WriteByte(PlotFlags(plot.StructureInfo));
			}, reliable: true);
			Diagnostics.Count("farm-sent", slice.Count);
		}
	}

	private static void Write(NetWriter w, StructuresData data)
	{
		w.WriteInt(data.ID);
		w.WriteVector3(data.Position);
		w.WriteFloat(data.GrowthStage);
		w.WriteInt(data.RemainingHarvests);
		w.WriteInt(data.WateredCount);
		w.WriteBool(data.Watered);
		w.WriteBool(data.Withered);
		w.WriteBool(data.HasBird);
		List<InventoryItem> inventory = data.Inventory;
		int num = ((inventory != null) ? Mathf.Min(inventory.Count, 255) : 0);
		w.WriteByte((byte)num);
		for (int i = 0; i < num; i++)
		{
			w.WriteInt(inventory[i].type);
			w.WriteInt(inventory[i].quantity);
		}
	}

	private static void OnPlots(NetReader reader)
	{
		if (MpSession.IsHost)
		{
			if (reader.Remaining == 5 && reader.ReadByte() == 0 && reader.ReadUInt() == MpSession.RoomEpoch &&
				Time.unscaledTime >= _allowRequestAt)
			{
				_allowRequestAt = Time.unscaledTime + 1f;
				PushSoon();
			}
			return;
		}
		if (!MpSession.IsClient || !MpSession.Connected || SaveHandoff.Receiving || SceneSync.HasPending ||
			PlayerFarming.Location != FollowerLocation.Base)
			return;
		byte b = reader.ReadByte();
		if (b > Batch)
			return;
		var plots = new (int id, Vector3 pos, float growth, int harvests, int wateredCount,
			bool watered, bool withered, bool bird, List<InventoryItem> stock)[b];
		for (int i = 0; i < b; i++)
		{
			int plotId = reader.ReadInt();
			Vector3 position = reader.ReadVector3();
			float num = reader.ReadFloat();
			int remainingHarvests = reader.ReadInt();
			int wateredCount = reader.ReadInt();
			bool flag = reader.ReadBool();
			bool flag2 = reader.ReadBool();
			bool hasBird = reader.ReadBool();
			byte b2 = reader.ReadByte();
			List<InventoryItem> list = new List<InventoryItem>(b2);
			for (int j = 0; j < b2; j++)
			{
				int type = reader.ReadInt();
				int quantity = reader.ReadInt();
				list.Add(new InventoryItem((InventoryItem.ITEM_TYPE)type, quantity));
			}
			plots[i] = (plotId, position, num, remainingHarvests, wateredCount, flag, flag2, hasBird, list);
		}
		if (reader.Remaining != b + 4 || reader.ReadUInt() != MpSession.RoomEpoch)
			return;
		foreach (var state in plots)
		{
			byte flags = reader.ReadByte();
			FarmPlot farmPlot = Find(state.id, state.pos);
			if (farmPlot == null)
			{
				Diagnostics.Count("farm-nomatch");
				continue;
			}
			StructuresData structureInfo = farmPlot.StructureInfo;
			if (structureInfo != null)
			{
				Diagnostics.Count("farm-shown");
				ulong before = Hash(structureInfo);
				structureInfo.GrowthStage = state.growth;
				structureInfo.RemainingHarvests = state.harvests;
				structureInfo.WateredCount = state.wateredCount;
				structureInfo.Watered = state.watered;
				structureInfo.Withered = state.withered;
				structureInfo.HasBird = state.bird;
				structureInfo.Inventory = state.stock;
				structureInfo.DefrostedCrop = (flags & 1) != 0;
				structureInfo.BenefitedFromFertilizer = (flags & 2) != 0;
				// A harvest followed immediately by replanting can arrive in one
				// snapshot. Vanilla only creates a controller when the old one is null.
				var current = farmPlot._activeCropController;
				var seed = farmPlot.StructureBrain.GetPlantedSeed();
				bool replace = current != null && (seed == null || (int)current.SeedType != seed.type);
				if (replace)
				{
					current.HideAll();
					Object.Destroy(current.gameObject);
					farmPlot._activeCropController = null;
				}
				if (replace || before != Hash(structureInfo) || (current == null && seed != null))
				{
					farmPlot.UpdateCropImage();
					farmPlot.HasChanged = true;
				}
			}
		}
	}

	internal static FarmPlot Find(int plotId, Vector3 position)
	{
		FarmPlot result = null;
		float best = MatchRadius * MatchRadius;
		foreach (FarmPlot farmPlot in FarmPlot.FarmPlots)
		{
			if (farmPlot == null || farmPlot.Structure == null || !(farmPlot.Structure.Brain is Structures_FarmerPlot brain) ||
				brain.Data == null || brain.Data.Destroyed || brain.Data.Location != PlayerFarming.Location)
				continue;
			float distance = ((Vector2)(brain.Data.Position - position)).sqrMagnitude;
			if (!(distance <= MatchRadius * MatchRadius))
				continue;
			farmPlot.StructureBrain = brain;
			if (plotId > 0 && brain.Data.ID == plotId)
				return farmPlot;
			if (distance < best)
			{
				result = farmPlot;
				best = distance;
			}
		}
		return result;
	}
}
