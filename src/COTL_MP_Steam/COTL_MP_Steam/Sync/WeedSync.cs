using System.Collections.Generic;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

// PlaceWeed instantiates a visual prefab directly. It never passes through
// StructureManager.AddStructure, so a save or StructureData alone misses it.
internal static class WeedSync
{
	private const int Limit = 8192;
	private const string Prefab = "Assets/Prefabs/Structures/Buildings/Weeds.prefab";
	// PlaceRubble and CreateWeeds can choose the same tile in a single load.
	// Use the host visual's instance ID, independent of persistent StructureID.
	private static readonly Dictionary<int, (Vector3 pos, byte type, byte growth)> Tiles = new();
	private static readonly Dictionary<int, WeedManager> Mirrors = new();
	private static readonly Queue<int> Pending = new();
	private static float _next;
	private static Transform _layer;
	private static int _generation;

	public static void Register()
	{
		MpSession.Register(MsgId.BaseWeeds, Receive);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += Clear;
	}

	private static void Clear()
	{
		_generation++;
		foreach (WeedManager weed in Mirrors.Values)
			if (weed != null)
				Object.Destroy(weed.gameObject);
		Mirrors.Clear();
		Pending.Clear();
		Tiles.Clear();
		_layer = null;
		_next = 0f;
	}

	private static Transform Layer()
	{
		if (PlayerFarming.Location != FollowerLocation.Base || LocationManager.LocationManagers == null ||
			!LocationManager.LocationManagers.TryGetValue(FollowerLocation.Base, out var manager) || manager == null)
			return null;
		return manager.StructureLayer != null ? manager.StructureLayer : manager.transform;
	}

	private static void Tick()
	{
		if (!MpSession.Connected || !Features.On(Feature.GuestMirror) || MMTransition.IsPlaying)
			return;
		Transform layer = Layer();
		if (layer != _layer || (layer == null && Mirrors.Count > 0))
		{
			Clear();
			_layer = layer;
		}
		if (layer == null)
			return;
		if (MpSession.IsHost)
		{
			if (Time.unscaledTime < _next || SaveHandoff.Sending)
				return;
			_next = Time.unscaledTime + 3f;
			Tiles.Clear();
			foreach (WeedManager weed in WeedManager.WeedManagers)
			{
				if (weed == null || weed.SelfInitialise || weed.transform.parent != layer ||
					weed.WeedTypeChosen < 0 || weed.ChosenWeed == null)
					continue;
				Tiles[weed.GetInstanceID()] = (weed.transform.position, (byte)weed.WeedTypeChosen, (byte)weed.GrowthStageOffset);
				if (Tiles.Count >= Limit)
					break;
			}
			MpSession.Send(MsgId.BaseWeeds, w =>
			{
				w.WriteUInt(MpSession.RoomEpoch);
				w.WriteUShort((ushort)Tiles.Count);
				foreach (var pair in Tiles)
				{
					w.WriteInt(pair.Key);
					w.WriteVector3(pair.Value.pos);
					w.WriteByte(pair.Value.type);
					w.WriteByte(pair.Value.growth);
				}
			}, reliable: true);
			return;
		}
		// Spread Addressables requests over frames on an overgrown base.
		for (int i = 0; i < 24 && Pending.Count > 0; i++)
		{
			int id = Pending.Dequeue();
			if (Mirrors.ContainsKey(id) || !Tiles.ContainsKey(id))
				continue;
			Mirrors[id] = null;
			int generation = _generation;
			Addressables_wrapper.InstantiateAsync(Prefab, layer, true, handle =>
			{
				GameObject obj = handle.Result;
				if (generation != _generation || layer == null || !Tiles.TryGetValue(id, out var tile))
				{
					if (obj != null)
						Object.Destroy(obj);
					return;
				}
				WeedManager weed = obj != null ? obj.GetComponent<WeedManager>() : null;
				if (weed == null)
				{
					Mirrors.Remove(id);
					return;
				}
				Mirrors[id] = weed;
				obj.transform.position = tile.pos;
				weed.Configure(tile.type, tile.growth);
			});
		}
	}

	private static void Receive(NetReader reader)
	{
		if (!MpSession.IsClient || !GuestMirror.BaseSimulationSuppressed || reader.ReadUInt() != MpSession.RoomEpoch ||
			SaveHandoff.Receiving || MMTransition.IsPlaying)
			return;
		Transform layer = Layer();
		int count = reader.ReadUShort();
		if (layer == null || count > Limit || reader.Remaining != count * 18)
			return;
		if (layer != _layer)
		{
			Clear();
			_layer = layer;
		}
		Tiles.Clear();
		Pending.Clear();
		for (int i = 0; i < count; i++)
		{
			int id = reader.ReadInt();
			Vector3 pos = reader.ReadVector3();
			byte type = reader.ReadByte(), growth = reader.ReadByte();
			if (!(pos.sqrMagnitude < 1000000f))
				continue;
			Tiles[id] = (pos, type, growth);
			if (!Mirrors.TryGetValue(id, out WeedManager weed) || (weed == null && !ReferenceEquals(weed, null)))
			{
				Mirrors.Remove(id);
				Pending.Enqueue(id);
			}
			else if (weed != null)
			{
				if (weed.transform.position != pos)
					weed.transform.position = pos;
				if (weed.WeedTypeChosen != type || weed.GrowthStageOffset != growth || weed.ChosenWeed == null)
					weed.Configure(type, growth);
			}
		}
		foreach (int id in new List<int>(Mirrors.Keys))
		{
			if (Tiles.ContainsKey(id))
				continue;
			WeedManager old = Mirrors[id];
			if (old != null)
				Object.Destroy(old.gameObject);
			Mirrors.Remove(id);
		}
	}
}
