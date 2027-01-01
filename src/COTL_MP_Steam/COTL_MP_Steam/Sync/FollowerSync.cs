using System;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using Data.Serialization;
using MessagePack;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class FollowerSync
{
	private const byte Recruited = 0;

	private const byte Changed = 1;

	private const float StateInterval = 2f;

	private const float FullStateSeconds = 60f;

	private const float FullRosterSeconds = 30f;

	private const int StateBatch = 12;

	private static readonly Dictionary<int, ulong> LastHash = new Dictionary<int, ulong>();

	private static readonly Dictionary<int, FollowerLocation> LoggedPendingMove = new Dictionary<int, FollowerLocation>();

	private static FieldInfo[] _cachedInfoFields;

	private static PropertyInfo[] _cachedInfoProperties;

	private static float _nextState;

	private static float _nextFullState;

	private static float _nextFullRoster;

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
		LoggedPendingMove.Clear();
	}

	public static void Register()
	{
		MpSession.Register(MsgId.FollowerChanged, OnChanged);
		MpSession.Register(MsgId.FollowerState, OnState);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			LastHash.Clear();
			LoggedPendingMove.Clear();
		};
	}

	private static void Tick()
	{
		if (!MpSession.IsHost || !MpSession.Connected || !InSyncedLocation || Time.unscaledTime < _nextState)
		{
			return;
		}
		_nextState = Time.unscaledTime + 2f;
		DataManager instance = DataManager.Instance;
		if (instance?.Followers == null)
		{
			return;
		}
		float unscaledTime = Time.unscaledTime;
		bool flag = unscaledTime >= _nextFullRoster;
		if (flag)
		{
			_nextFullRoster = unscaledTime + 30f;
		}
		FollowerRosterSync.HostTick(instance, flag);
		bool flag2 = unscaledTime >= _nextFullState;
		if (flag2)
		{
			_nextFullState = unscaledTime + 60f;
			Diagnostics.Count("followerstate-full");
		}
		List<byte[]> list = new List<byte[]>();
		foreach (FollowerInfo follower in instance.Followers)
		{
			if (follower != null)
			{
				byte[] array;
				try
				{
					array = MessagePackSerializer.Serialize(follower, MPSerialization.options);
				}
				catch
				{
					continue;
				}
				ulong num = Hash(array);
				if (flag2 || !LastHash.TryGetValue(follower.ID, out var value) || value != num)
				{
					LastHash[follower.ID] = num;
					list.Add(array);
				}
			}
		}
		for (int i = 0; i < list.Count; i += 12)
		{
			List<byte[]> slice = list.GetRange(i, Mathf.Min(12, list.Count - i));
			MpSession.Send(MsgId.FollowerState, (NetWriter w) =>
			{
				w.WriteByte((byte)slice.Count);
				foreach (byte[] item in slice)
				{
					w.WriteBytes(item, 0, item.Length);
				}
			}, reliable: true);
		}
	}

	private static void OnState(NetReader reader)
	{
		byte b = reader.ReadByte();
		List<byte[]> list = new List<byte[]>(b);
		for (int i = 0; i < b; i++)
		{
			list.Add(reader.ReadBytes());
		}
		if (!MpSession.IsClient || !MpSession.Connected)
		{
			return;
		}
		int num = 0;
		foreach (byte[] item in list)
		{
			FollowerInfo followerInfo;
			try
			{
				followerInfo = MessagePackSerializer.Deserialize<FollowerInfo>(item, MPSerialization.options);
			}
			catch (Exception ex)
			{
				MpLog.Warn("reading follower state: " + ex.Message);
				continue;
			}
			if (followerInfo != null && ApplyState(followerInfo))
			{
				num++;
			}
		}
		if (num > 0)
		{
			Diagnostics.Count("followerstate-shown", num);
		}
	}

	private static bool ApplyState(FollowerInfo info)
	{
		Follower follower = FollowerManager.FindFollowerByID(info.ID);
		FollowerInfo followerInfo = follower?.Brain?._directInfoAccess;
		if (followerInfo == null)
		{
			foreach (FollowerInfo follower2 in DataManager.Instance.Followers)
			{
				if (follower2.ID == info.ID)
				{
					followerInfo = follower2;
					break;
				}
			}
		}
		if (followerInfo == null)
		{
			FollowerRosterSync.Create(info);
			return false;
		}
		string text = Look(followerInfo);
		Thought cursedState = followerInfo.CursedState;
		FollowerLocation location = followerInfo.Location;
		CopyInto(info, followerInfo);
		MoveLikeTheHost(followerInfo, location);
		if (follower?.Spine?.Skeleton != null && text != Look(followerInfo))
		{
			FollowerBrain.SetFollowerCostume(follower.Spine.Skeleton, followerInfo, hooded: false, forceUpdate: true);
		}
		if (cursedState != followerInfo.CursedState && follower?.Brain != null)
		{
			try
			{
				follower.Brain.CheckChangeState();
			}
			catch (Exception ex)
			{
				MpLog.Warn("refreshing " + followerInfo.Name + "'s state after the host's change: " + ex.Message);
			}
		}
		return true;
	}

	private static bool Walkable(FollowerLocation location)
	{
		return location == FollowerLocation.Base || location == FollowerLocation.Church || location == FollowerLocation.DoorRoom || location == FollowerLocation.DLC_ShrineRoom;
	}

	private static void MoveLikeTheHost(FollowerInfo target, FollowerLocation before)
	{
		FollowerLocation location = target.Location;
		if (location == before)
		{
			LoggedPendingMove.Remove(target.ID);
			return;
		}
		if (Walkable(location) && Walkable(before))
		{
			FollowerBrain followerBrain = FollowerBrain.FindBrainByID(target.ID);
			if (followerBrain != null)
			{
				if (RitualSync.Active)
				{
					target.Location = before;
					return;
				}
				// If a stale AttendTeaching task is holding the follower in Church while Host moved them back to Base,
				// complete the teaching task so they don't ping-pong Church <-> Base every 2 seconds!
				if (before == FollowerLocation.Church && location == FollowerLocation.Base && followerBrain.CurrentTaskType == FollowerTaskType.AttendTeaching)
				{
					try { followerBrain.CompleteCurrentTask(); } catch { }
				}
				target.Location = before;
				followerBrain.DesiredLocation = location;
				if (!LoggedPendingMove.TryGetValue(target.ID, out FollowerLocation prevTarget) || prevTarget != location)
				{
					LoggedPendingMove[target.ID] = location;
					MpLog.Info($"{target.Name} moves from {before} to {location}, as on the host");
				}
			}
		}
	}

	private static string Look(FollowerInfo info)
	{
		return $"{info.Outfit}|{info.Necklace}|{info.SkinName}|{info.SkinColour}|{info.Hat}|{info.Clothing}|{info.ClothingVariant}|{info.SkinCharacter}|{info.SkinVariation}|{info.ShowingNecklace}";
	}

	private static ulong Hash(byte[] bytes)
	{
		ulong num = 14695981039346656037uL;
		foreach (byte b in bytes)
		{
			num = (num ^ b) * 1099511628211L;
		}
		return num;
	}

	public static void HostRecruited(FollowerRecruit recruit)
	{
		if (recruit?.Follower?.Brain != null)
		{
			Send(0, recruit.Follower.Brain._directInfoAccess, recruit.transform.position);
		}
	}

	public static void HostReindoctrinated(Follower follower)
	{
		if (follower?.Brain != null)
		{
			Send(1, follower.Brain._directInfoAccess, follower.transform.position);
		}
	}

	private static void Send(byte kind, FollowerInfo info, Vector3 position)
	{
		if (MpSession.Connected && !InteractSync.Replaying && info != null)
		{
			byte[] payload;
			try
			{
				payload = MessagePackSerializer.Serialize(info, MPSerialization.options);
			}
			catch (Exception ex)
			{
				MpLog.Warn("serialising follower " + info.ID + ": " + ex.Message);
				return;
			}
			MpSession.Send(MsgId.FollowerChanged, (NetWriter w) =>
			{
				w.WriteByte(kind);
				w.WriteVector3(position);
				w.WriteBytes(payload, 0, payload.Length);
			}, reliable: true);
			MpLog.Info(string.Format("follower {0} ({1}) {2}; told {3}", info.Name, info.ID, (kind == 0) ? "recruited" : "changed", MpSession.PeerName));
		}
	}

	private static void OnChanged(NetReader reader)
	{
		byte b = reader.ReadByte();
		Vector3 position = reader.ReadVector3();
		byte[] array = reader.ReadBytes();
		if (!MpSession.Connected)
		{
			return;
		}
		FollowerInfo followerInfo;
		try
		{
			followerInfo = MessagePackSerializer.Deserialize<FollowerInfo>(array, MPSerialization.options);
		}
		catch (Exception ex)
		{
			MpLog.Warn("reading follower change: " + ex.Message);
			return;
		}
		if (followerInfo == null)
		{
			return;
		}
		InteractSync.Replaying = true;
		try
		{
			if (b == 0)
			{
				ApplyRecruited(followerInfo, position);
			}
			else
			{
				ApplyChanged(followerInfo);
			}
		}
		catch (Exception ex2)
		{
			MpLog.Warn($"applying follower {followerInfo.ID}: {ex2.Message}");
		}
		finally
		{
			InteractSync.Replaying = false;
		}
	}

	private static void ApplyRecruited(FollowerInfo info, Vector3 position)
	{
		FollowerRecruit followerRecruit = null;
		FollowerRecruit[] array = UnityEngine.Object.FindObjectsOfType<FollowerRecruit>();
		foreach (FollowerRecruit followerRecruit2 in array)
		{
			if (followerRecruit2?.Follower?.Brain?.Info != null && followerRecruit2.Follower.Brain.Info.ID == info.ID)
			{
				followerRecruit = followerRecruit2;
				break;
			}
		}
		if (followerRecruit != null)
		{
			CopyInto(info, followerRecruit.Follower.Brain._directInfoAccess);
			FollowerManager.RecruitFollower(followerRecruit, followPlayer: false);
			followerRecruit.Follower.Brain.Info.Outfit = FollowerOutfitType.Follower;
			followerRecruit.Follower.SetOutfit(FollowerOutfitType.Follower, hooded: false);
			FollowerBrain.SetFollowerCostume(followerRecruit.Follower.Spine.Skeleton, followerRecruit.Follower.Brain._directInfoAccess, hooded: false, forceUpdate: true);
			followerRecruit.Follower.Brain.CompleteCurrentTask();
			UnityEngine.Object.Destroy(followerRecruit);
			MpLog.Info(info.Name + " joined the cult (recruited by " + MpSession.PeerName + ")");
			SpawnNextInLine(info);
			return;
		}
		foreach (FollowerInfo follower in DataManager.Instance.Followers)
		{
			if (follower.ID == info.ID)
			{
				CopyInto(info, follower);
				MpLog.Info(info.Name + " was already in the cult here; details refreshed");
				return;
			}
		}
		FollowerManager.RemoveRecruit(info.ID);
		FollowerManager.CreateNewFollower(info, position);
		MpLog.Info(info.Name + " joined the cult (spawned from " + MpSession.PeerName + "'s recruit)");
		SpawnNextInLine(info);
	}

	private static void SpawnNextInLine(FollowerInfo info)
	{
		if (info.CursedState == Thought.Child)
		{
			return;
		}
		BiomeBaseManager instance = BiomeBaseManager.Instance;
		if (instance == null || instance.RecruitSpawnLocation == null || DataManager.Instance.Followers_Recruit.Count == 0)
		{
			return;
		}
		try
		{
			FollowerManager.SpawnExistingRecruitsInBase(instance.RecruitSpawnLocation.transform.position);
			MpLog.Info($"the next recruit steps up on this side too ({DataManager.Instance.Followers_Recruit.Count} waiting)");
		}
		catch (Exception ex)
		{
			MpLog.Warn("spawning the next recruit: " + ex.Message);
		}
	}

	private static void ApplyChanged(FollowerInfo info)
	{
		Follower follower = FollowerManager.FindFollowerByID(info.ID);
		if (follower?.Brain != null)
		{
			CopyInto(info, follower.Brain._directInfoAccess);
			FollowerBrain.SetFollowerCostume(follower.Spine.Skeleton, follower.Brain._directInfoAccess, hooded: false, forceUpdate: true);
			MpLog.Info(info.Name + " was re-indoctrinated by " + MpSession.PeerName);
			return;
		}
		foreach (FollowerInfo follower2 in DataManager.Instance.Followers)
		{
			if (follower2.ID == info.ID)
			{
				CopyInto(info, follower2);
				return;
			}
		}
		MpLog.Info($"follower {info.ID} not found here to update");
	}

	private static void CopyInto(FollowerInfo source, FollowerInfo target)
	{
		if (source == null || target == null || source == target)
		{
			return;
		}
		if (_cachedInfoFields == null)
		{
			List<FieldInfo> fs = new List<FieldInfo>();
			foreach (FieldInfo f in typeof(FollowerInfo).GetFields(BindingFlags.Instance | BindingFlags.Public))
			{
				if (!f.IsInitOnly) fs.Add(f);
			}
			_cachedInfoFields = fs.ToArray();
		}
		if (_cachedInfoProperties == null)
		{
			List<PropertyInfo> ps = new List<PropertyInfo>();
			foreach (PropertyInfo p in typeof(FollowerInfo).GetProperties(BindingFlags.Instance | BindingFlags.Public))
			{
				if (p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && p.GetCustomAttribute<KeyAttribute>() != null) ps.Add(p);
			}
			_cachedInfoProperties = ps.ToArray();
		}
		for (int i = 0; i < _cachedInfoFields.Length; i++)
		{
			FieldInfo fieldInfo = _cachedInfoFields[i];
			fieldInfo.SetValue(target, fieldInfo.GetValue(source));
		}
		for (int i = 0; i < _cachedInfoProperties.Length; i++)
		{
			PropertyInfo propertyInfo = _cachedInfoProperties[i];
			propertyInfo.SetValue(target, propertyInfo.GetValue(source));
		}
	}
}
