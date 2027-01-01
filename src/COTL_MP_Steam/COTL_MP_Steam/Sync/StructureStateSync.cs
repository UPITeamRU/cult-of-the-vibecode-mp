using System;
using System.Collections.Generic;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class StructureStateSync
{
	private struct State
	{
		public bool Collapsed;

		public bool Snowed;

		public bool Aflame;

		public Vector3 Position;

		public Vector2Int Grid;

		public int Direction;

		public bool Matches(State other)
		{
			if (Collapsed == other.Collapsed && Snowed == other.Snowed && Aflame == other.Aflame && Direction == other.Direction && Grid == other.Grid)
			{
				return (Position - other.Position).sqrMagnitude < 0.0001f;
			}
			return false;
		}
	}

	private const float Interval = 0.5f;

	private const float FullResendSeconds = 30f;

	private const int Batch = 24;

	private static readonly Dictionary<int, State> Last = new Dictionary<int, State>();

	private static float _next;

	private static float _nextFull;

	internal static void ForcePushNow()
	{
		_next = 0f;
	}

	internal static void ResetForSave()
	{
		Last.Clear();
		_next = 0f;
		_nextFull = 0f;
	}

	private static bool SyncedLocation(FollowerLocation loc)
	{
		return loc == FollowerLocation.Base || loc == FollowerLocation.Church || loc == FollowerLocation.DoorRoom || loc == FollowerLocation.DLC_ShrineRoom;
	}

	public static void Register()
	{
		MpSession.Register(MsgId.StructureState, OnState);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += ResetForSave;
	}

	private static State Read(StructuresData data)
	{
		return new State
		{
			Collapsed = data.IsCollapsed,
			Snowed = data.IsSnowedUnder,
			Aflame = data.IsAflame,
			Position = data.Position,
			Grid = data.GridTilePosition,
			Direction = data.Direction
		};
	}

	private static void Tick()
	{
		if (!MpSession.IsHost || !MpSession.Connected || Time.unscaledTime < _next)
		{
			return;
		}
		_next = Time.unscaledTime + 0.5f;
		if (MMTransition.IsPlaying || SaveHandoff.Sending)
		{
			return;
		}
		List<StructureBrain> allBrains = StructureBrain.AllBrains;
		if (allBrains == null || allBrains.Count == 0)
		{
			return;
		}
		bool flag = Time.unscaledTime >= _nextFull;
		if (flag)
		{
			_nextFull = Time.unscaledTime + 30f;
			Diagnostics.Count("structstate-full");
		}
		List<StructuresData> list = new List<StructuresData>();
		foreach (StructureBrain item in allBrains)
		{
			StructuresData structuresData = item?.Data;
			if (structuresData == null || !SyncedLocation(structuresData.Location))
			{
				continue;
			}
			if (structuresData.Type == StructureBrain.TYPES.WEEDS || structuresData.Type == StructureBrain.TYPES.PLACEMENT_REGION || (item is Structures_BerryBush bb && bb.IsCrop))
			{
				continue;
			}
			State state = Read(structuresData);
			if (flag || !Last.TryGetValue(structuresData.ID, out var value) || !value.Matches(state))
			{
				bool flag2 = Last.ContainsKey(structuresData.ID);
				Last[structuresData.ID] = state;
				if (flag2)
				{
					list.Add(structuresData);
				}
			}
		}
		if (list.Count == 0)
		{
			return;
		}
		for (int i = 0; i < list.Count; i += 24)
		{
			List<StructuresData> slice = list.GetRange(i, Mathf.Min(24, list.Count - i));
			MpSession.Send(MsgId.StructureState, (NetWriter w) =>
			{
				w.WriteByte((byte)slice.Count);
				foreach (StructuresData item2 in slice)
				{
					w.WriteInt(item2.ID);
					w.WriteInt(ApiParity.ToWire(typeof(StructureBrain.TYPES).Name, (int)item2.Type));
					w.WriteBool(item2.IsCollapsed);
					w.WriteBool(item2.IsSnowedUnder);
					w.WriteBool(item2.IsAflame);
					w.WriteVector3(item2.Position);
					w.WriteInt(item2.GridTilePosition.x);
					w.WriteInt(item2.GridTilePosition.y);
					w.WriteInt(item2.Direction);
				}
			}, reliable: true);
			Diagnostics.Count("structstate-sent", slice.Count);
		}
	}

	private static void OnState(NetReader reader)
	{
		byte b = reader.ReadByte();
		for (int i = 0; i < b; i++)
		{
			int id = reader.ReadInt();
			StructureBrain.TYPES type = (StructureBrain.TYPES)ApiParity.FromWire(typeof(StructureBrain.TYPES).Name, reader.ReadInt());
			bool flag = reader.ReadBool();
			bool flag2 = reader.ReadBool();
			bool isAflame = reader.ReadBool();
			Vector3 vector = reader.ReadVector3();
			int x = reader.ReadInt();
			int y = reader.ReadInt();
			int num = reader.ReadInt();
			if (!MpSession.IsClient || !MpSession.Connected || SaveHandoff.Receiving || SceneSync.HasPending || !SyncedLocation(PlayerFarming.Location))
			{
				continue;
			}
			StructureBrain structureBrain = StructureSync.FindBrain(id, type, vector, null, 0.75f) ?? Find(id, type);
			if (structureBrain == null || structureBrain.Data == null)
			{
				Diagnostics.Count("structstate-nomatch");
				continue;
			}
			StructuresData data = structureBrain.Data;
			bool wasCollapsed = data.IsCollapsed;
			bool wasSnowed = data.IsSnowedUnder;
			bool wasAflame = data.IsAflame;
			bool flag3 = wasCollapsed || wasSnowed;
			bool flag4 = flag | flag2;
			bool flag5 = (data.Position - vector).sqrMagnitude > 0.0001f || data.GridTilePosition != new Vector2Int(x, y) || data.Direction != num;
			data.Position = vector;
			data.GridTilePosition = new Vector2Int(x, y);
			data.Direction = num;
			using (StructureSync.Suppress())
			{
				try
				{
					if (flag3 && !flag4)
					{
						if (wasSnowed && !wasCollapsed)
						{
							structureBrain.Defrost();
						}
						else if (structureBrain is Structures_Bed bed)
						{
							bed.Rebuild();
						}
						else
						{
							structureBrain.Repaired();
						}
					}
					else if (!flag3 & flag)
					{
						structureBrain.Collapse(showNotifications: false);
					}
					else if (!flag3 & flag2)
					{
						structureBrain.SnowedUnder(showNotifications: false);
					}
					else
					{
						data.IsCollapsed = flag;
						data.IsSnowedUnder = flag2;
					}
					if (wasAflame && !isAflame)
					{
						structureBrain.SetExtinguished();
					}
					else
					{
						data.IsAflame = isAflame;
					}
					if (flag5)
					{
						Reposition(structureBrain, vector, num);
					}
				}
				catch (Exception ex)
				{
					MpLog.Warn($"matching {data.Type}'s state from {MpSession.PeerName}: {ex.Message}");
				}
			}
			Diagnostics.Count("structstate-shown");
		}
	}

	private static void Reposition(StructureBrain brain, Vector3 position, int direction)
	{
		Structure[] array = UnityEngine.Object.FindObjectsOfType<Structure>();
		foreach (Structure structure in array)
		{
			if (!(structure == null) && structure.Brain == brain)
			{
				structure.transform.position = position;
				Vector3 localScale = structure.transform.localScale;
				localScale.x = Mathf.Abs(localScale.x) * ((direction < 0) ? (-1f) : 1f);
				structure.transform.localScale = localScale;
				break;
			}
		}
	}

	private static StructureBrain Find(int id, StructureBrain.TYPES type)
	{
		List<StructureBrain> allBrains = StructureBrain.AllBrains;
		if (allBrains == null)
		{
			return null;
		}
		foreach (StructureBrain item in allBrains)
		{
			if (item != null && item.Data != null && item.Data.ID == id && item.Data.Type == type)
			{
				return item;
			}
		}
		return null;
	}
}
