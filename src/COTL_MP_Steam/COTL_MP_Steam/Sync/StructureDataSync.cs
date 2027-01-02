using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using Data.Serialization;
using Lamb.UI;
using MMTools;
using MessagePack;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class StructureDataSync
{
	private struct Entry
	{
		public int Id;

		public StructureBrain.TYPES Type;

		public Vector3 Position;

		public byte[] Payload;
	}

	private const float Interval = 0.25f;

	private const float FullSeconds = 30f;

	private const float LogSeconds = 10f;

	private const int ScanPerTick = 48;

	private const int ApplyPerTick = 48;

	private const int MessageBytes = 49152;

	private const float MatchRadius = 0.75f;

	private static readonly HashSet<string> LeftLocal = new HashSet<string>
	{
		"ID", "Type", "VariantIndex", "PrefabPath", "Location", "DontLoadMe", "Destroyed", "IgnoreGrid", "IsObstruction", "DoesNotOccupyGrid",
		"TILE_WIDTH", "TILE_HEIGHT", "GridX", "GridY", "Bounds", "Position", "Offset", "OffsetMax", "GridTilePosition", "PlacementRegionPosition",
		"Direction", "Rotation", "Dir", "pathData", "IsCollapsed", "IsAflame", "IsSnowedUnder", "ToBuildType", "UpgradeFromType", "RequiresType",
		"Animation", "StartingScale"
	};

	private static readonly Dictionary<int, ulong> Last = new Dictionary<int, ulong>();

	private static readonly Dictionary<int, Entry> Pending = new Dictionary<int, Entry>();

	private static readonly List<int> PendingOrder = new List<int>();

	private static List<MemberInfo> _members;

	private static float _next;

	private static float _nextFull;

	private static int _cursor;

	private static float _nextLog;

	private static int _sentCount;

	private static int _shownCount;

	private static int _missCount;

	public static bool GuestHolds => GuestMirror.Active;

	internal static void ResetForSave()
	{
		Last.Clear();
		Pending.Clear();
		PendingOrder.Clear();
		_next = 0f;
		_nextFull = 0f;
		_cursor = 0;
	}

	public static void Register()
	{
		MpSession.Register(MsgId.StructureData, OnData);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			ResetForSave();
			_nextLog = 0f;
			_sentCount = 0;
			_shownCount = 0;
			_missCount = 0;
		};
	}

	private static bool Synced(StructuresData data)
	{
		FollowerLocation loc = data.Location;
		return loc == FollowerLocation.Base || loc == FollowerLocation.Church || loc == FollowerLocation.DoorRoom || loc == FollowerLocation.DLC_ShrineRoom;
	}

	private static bool Owned(StructureBrain brain)
	{
		if (!(brain is Structures_BuildSite) && !(brain is Structures_BuildSiteProject) && !(brain is Structures_FarmerPlot) && !(brain is Structures_Rubble) && !(brain is Structures_Tree) && !(brain is Structures_BerryBush) && !(brain is Structures_Weeds) && !(brain is Structures_Snow_Pile) && !(brain is Structures_IceBlock) && !(brain is Structures_Poop) && !(brain is Structures_Waste) && !(brain is Structures_Meal) && !(brain is Structures_DeadWorshipper))
		{
			return !(brain is Structures_PlacementRegion);
		}
		return false;
	}

	private static void Tick()
	{
		if (MpSession.Connected && Features.On(Feature.StructureData))
		{
			if (MpSession.IsHost)
			{
				HostTick();
			}
			else if (Pending.Count > 0 && GuestHolds && UIMenuBase.ActiveMenus.Count == 0 && !MMTransition.IsPlaying)
			{
				ApplyPending();
			}
			Report();
		}
	}

	private static void HostTick()
	{
		float unscaledTime = Time.unscaledTime;
		if (unscaledTime < _next)
		{
			return;
		}
		_next = unscaledTime + 0.25f;
		if (MMTransition.IsPlaying || SaveHandoff.Sending)
		{
			return;
		}
		if (unscaledTime >= _nextFull)
		{
			_nextFull = unscaledTime + 30f;
			Last.Clear();
			Diagnostics.Count("structdata-full");
		}
		List<StructureBrain> allBrains = StructureBrain.AllBrains;
		if (allBrains == null || allBrains.Count == 0)
		{
			return;
		}
		if (_cursor >= allBrains.Count)
		{
			_cursor = 0;
		}
		List<Entry> list = new List<Entry>();
		int num = 0;
		while (num < 48 && num < allBrains.Count)
		{
			StructureBrain structureBrain = allBrains[_cursor];
			_cursor = (_cursor + 1) % allBrains.Count;
			num++;
			StructuresData structuresData = structureBrain?.Data;
			if (structuresData == null || !Synced(structuresData) || !Owned(structureBrain))
			{
				continue;
			}
			byte[] array = Serialize(structuresData);
			if (array != null)
			{
				ulong num2 = Hash(array);
				if (!Last.TryGetValue(structuresData.ID, out var value) || value != num2)
				{
					Last[structuresData.ID] = num2;
					list.Add(new Entry
					{
						Id = structuresData.ID,
						Type = structuresData.Type,
						Position = structuresData.Position,
						Payload = array
					});
				}
			}
		}
		if (list.Count == 0)
		{
			return;
		}
		int num3 = 0;
		while (num3 < list.Count)
		{
			int num4 = 0;
			int i;
			for (i = num3; i < list.Count && (i == num3 || num4 + list[i].Payload.Length < 49152); i++)
			{
				num4 += list[i].Payload.Length;
			}
			List<Entry> slice = list.GetRange(num3, i - num3);
			MpSession.Send(MsgId.StructureData, (NetWriter w) =>
			{
				w.WriteUShort((ushort)slice.Count);
				foreach (Entry item in slice)
				{
					w.WriteInt(item.Id);
					w.WriteInt(ApiParity.ToWire(typeof(StructureBrain.TYPES).Name, (int)item.Type));
					w.WriteVector3(item.Position);
					w.WriteBytes(item.Payload, 0, item.Payload.Length);
				}
			}, reliable: true);
			Diagnostics.Count("structdata-sent", slice.Count);
			_sentCount += slice.Count;
			num3 = i;
		}
	}

	private static void OnData(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		for (int i = 0; i < num; i++)
		{
			Entry value = new Entry
			{
				Id = reader.ReadInt(),
				Type = (StructureBrain.TYPES)ApiParity.FromWire(typeof(StructureBrain.TYPES).Name, reader.ReadInt()),
				Position = reader.ReadVector3(),
				Payload = reader.ReadBytes()
			};
			if (MpSession.IsClient && !SaveHandoff.Receiving && !SceneSync.HasPending)
			{
				if (!Pending.ContainsKey(value.Id))
				{
					PendingOrder.Add(value.Id);
				}
				Pending[value.Id] = value;
			}
		}
	}

	private static void ApplyPending()
	{
		int num = 0;
		while (num < 48 && PendingOrder.Count > 0)
		{
			int key = PendingOrder[0];
			PendingOrder.RemoveAt(0);
			if (Pending.TryGetValue(key, out var value))
			{
				Pending.Remove(key);
				num++;
				try
				{
					Apply(value);
				}
				catch (Exception ex)
				{
					MpLog.Warn($"applying the host's {value.Type} {value.Id}: {ex.Message}");
				}
			}
		}
	}

	internal static void ForcePush(StructureBrain brain)
	{
		if (!MpSession.IsHost || !MpSession.Connected || brain?.Data == null || !Owned(brain) || !Synced(brain.Data))
		{
			return;
		}
		StructuresData data = brain.Data;
		byte[] array = Serialize(data);
		if (array == null)
		{
			return;
		}
		Last[data.ID] = Hash(array);
		Entry entry = new Entry
		{
			Id = data.ID,
			Type = data.Type,
			Position = data.Position,
			Payload = array
		};
		MpSession.Send(MsgId.StructureData, (NetWriter w) =>
		{
			w.WriteUShort(1);
			w.WriteInt(entry.Id);
			w.WriteInt(ApiParity.ToWire(typeof(StructureBrain.TYPES).Name, (int)entry.Type));
			w.WriteVector3(entry.Position);
			w.WriteBytes(entry.Payload, 0, entry.Payload.Length);
		}, reliable: true);
		Diagnostics.Count("structdata-sent", 1);
		_sentCount++;
	}

	internal static void TryApplyPendingFor(StructureBrain brain)
	{
		if (!MpSession.IsClient || brain?.Data == null || !Owned(brain))
		{
			return;
		}
		if (StructureSync.Registry.TryDequeuePendingData(brain.Data.ID, (int)brain.Data.Type, StructureSync.ToNet(brain.Data.Position), out byte[] payload, MatchRadius) && payload != null)
		{
			ApplyToBrain(brain, payload);
		}
	}

	private static void Apply(Entry entry)
	{
		StructureBrain structureBrain = StructureSync.FindBrain(entry.Id, entry.Type, entry.Position, null, MatchRadius);
		if (structureBrain?.Data == null || !Owned(structureBrain))
		{
			// Queue out-of-order StructureData in StructureMatchRegistry until the structure spawns/completes
			StructureSync.Registry.QueuePendingData(entry.Id, (int)entry.Type, StructureSync.ToNet(entry.Position), entry.Payload, Time.unscaledTime);
			Diagnostics.Count("structdata-queued");
			_missCount++;
			return;
		}
		ApplyToBrain(structureBrain, entry.Payload);
	}

	private static void ApplyToBrain(StructureBrain structureBrain, byte[] payload)
	{
		StructuresData structuresData = Deserialize(payload);
		if (structuresData == null)
		{
			return;
		}
		StructuresData data = structureBrain.Data;
		byte[] array = Serialize(data);
		int num = Total(data.Inventory);
		ulong num2 = Stock(data.Inventory);
		int fuel = data.Fuel;
		int soulCount = data.SoulCount;
		Copy(structuresData, data);
		byte[] array2 = Serialize(data);
		if (array == null || array2 == null || !SameBytes(array, array2))
		{
			Diagnostics.Count("structdata-shown");
			_shownCount++;
			int num3 = Total(data.Inventory);
			if (structureBrain is Structures_OfferingShrine)
				foreach (var shrine in Interaction_OfferingShrine.Shrines)
					if (shrine != null && shrine.Structure?.Brain == structureBrain)
						shrine.ShowItem();
			if (num3 > num)
			{
				structureBrain.OnItemDeposited?.Invoke();
				// Vanilla updates these indicators from a worker's DepositItem,
				// which never runs when stock is received via StructureData.
				if (structureBrain is Structures_LumberjackStation)
					foreach (var station in LumberjackStation.LumberjackStations)
						if (station != null && station.Structure?.Brain == structureBrain)
							station.UpdateChest();
			}
			else if (num3 < num || Stock(data.Inventory) != num2)
			{
				structureBrain.OnItemRemoved?.Invoke();
				if (structureBrain is Structures_CollectedResourceChest)
				{
					foreach (var chest in UnityEngine.Object.FindObjectsOfType<Interaction_CollectedResources>())
						if (chest.structure?.Brain == structureBrain)
							chest.UpdateImage();
				}
			}
			if (data.Fuel != fuel)
			{
				structureBrain.OnFuelModified?.Invoke((data.MaxFuel > 0) ? ((float)data.Fuel / (float)data.MaxFuel) : 0f);
			}
			if (data.SoulCount != soulCount)
			{
				structureBrain.OnSoulsGained?.Invoke(data.SoulCount - soulCount);
			}
		}
	}

	private static ulong Stock(List<InventoryItem> inventory)
	{
		ulong num = 14695981039346656037uL;
		if (inventory == null)
		{
			return num;
		}
		foreach (InventoryItem item in inventory)
		{
			if (item != null)
			{
				num = (num ^ (uint)item.type) * 1099511628211L;
				num = (num ^ (uint)item.quantity) * 1099511628211L;
			}
		}
		return num;
	}

	private static int Total(List<InventoryItem> inventory)
	{
		if (inventory == null)
		{
			return 0;
		}
		int num = 0;
		foreach (InventoryItem item in inventory)
		{
			if (item != null)
			{
				num += item.quantity;
			}
		}
		return num;
	}

	private static StructureBrain Find(int id, StructureBrain.TYPES type, Vector3 position)
	{
		return StructureSync.FindBrain(id, type, position, null, COTL_MP_Steam.Core.Sync.StructureMatchRegistry.DefaultFallbackRadius);
	}

	private static List<MemberInfo> Members()
	{
		if (_members != null)
		{
			return _members;
		}
		_members = new List<MemberInfo>();
		Type type = typeof(StructuresData);
		while (type != null && type != typeof(object))
		{
			FieldInfo[] fields = type.GetFields(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			foreach (FieldInfo fieldInfo in fields)
			{
				if (!fieldInfo.IsInitOnly && fieldInfo.GetCustomAttribute<KeyAttribute>() != null && !LeftLocal.Contains(fieldInfo.Name))
				{
					_members.Add(fieldInfo);
				}
			}
			PropertyInfo[] properties = type.GetProperties(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			foreach (PropertyInfo propertyInfo in properties)
			{
				if (propertyInfo.CanRead && propertyInfo.CanWrite && propertyInfo.GetIndexParameters().Length == 0 && propertyInfo.GetCustomAttribute<KeyAttribute>() != null && !LeftLocal.Contains(propertyInfo.Name))
				{
					_members.Add(propertyInfo);
				}
			}
			type = type.BaseType;
		}
		return _members;
	}

	private static void Copy(StructuresData source, StructuresData target)
	{
		foreach (MemberInfo item in Members())
		{
			try
			{
				if (item is FieldInfo fieldInfo)
				{
					fieldInfo.SetValue(target, Merge(fieldInfo.GetValue(target), fieldInfo.GetValue(source)));
				}
				else if (item is PropertyInfo propertyInfo)
				{
					propertyInfo.SetValue(target, Merge(propertyInfo.GetValue(target), propertyInfo.GetValue(source)));
				}
			}
			catch (Exception ex)
			{
				MpLog.Warn($"copying {item.Name} of {target.Type} {target.ID}: {ex.Message}");
			}
		}
	}

	private static object Merge(object current, object incoming)
	{
		if (current is IList { IsFixedSize: false, IsReadOnly: false } list && (incoming == null || incoming.GetType() == current.GetType()))
		{
			list.Clear();
			if (incoming is IList list2)
			{
				foreach (object item in list2)
				{
					list.Add(item);
				}
			}
			return current;
		}
		if (current is IDictionary { IsFixedSize: false, IsReadOnly: false } dictionary && (incoming == null || incoming.GetType() == current.GetType()))
		{
			dictionary.Clear();
			if (incoming is IDictionary dictionary2)
			{
				foreach (DictionaryEntry item2 in dictionary2)
				{
					dictionary[item2.Key] = item2.Value;
				}
			}
			return current;
		}
		return incoming;
	}

	private static void Report()
	{
		if (!(Time.unscaledTime < _nextLog))
		{
			_nextLog = Time.unscaledTime + 10f;
			if (_sentCount > 0)
			{
				MpLog.Info($"structure data sent to {MpSession.PeerName}: {_sentCount} changed");
			}
			if (_shownCount > 0 || _missCount > 0)
			{
				MpLog.Info($"structure data from the host: {_shownCount} changed, {_missCount} not found here, {Pending.Count} waiting");
			}
			_sentCount = 0;
			_shownCount = 0;
			_missCount = 0;
		}
	}

	private static byte[] Serialize(StructuresData data)
	{
		try
		{
			return MessagePackSerializer.Serialize(data, MPSerialization.options);
		}
		catch (Exception ex)
		{
			MpLog.Warn($"serialising {data.Type} {data.ID}: {ex.Message}");
			return null;
		}
	}

	private static StructuresData Deserialize(byte[] payload)
	{
		try
		{
			return MessagePackSerializer.Deserialize<StructuresData>(payload, MPSerialization.options);
		}
		catch (Exception ex)
		{
			MpLog.Warn("reading host structure data: " + ex.Message);
			return null;
		}
	}

	private static ulong Hash(byte[] payload)
	{
		ulong num = 14695981039346656037uL;
		foreach (byte b in payload)
		{
			num = (num ^ b) * 1099511628211L;
		}
		return num;
	}

	private static bool SameBytes(byte[] a, byte[] b)
	{
		if (a == null || b == null || a.Length != b.Length)
		{
			return false;
		}
		for (int i = 0; i < a.Length; i++)
		{
			if (a[i] != b[i])
			{
				return false;
			}
		}
		return true;
	}
}
