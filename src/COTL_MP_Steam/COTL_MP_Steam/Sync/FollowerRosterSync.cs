using System;
using System.Collections.Generic;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using Data.Serialization;
using MessagePack;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class FollowerRosterSync
{
	private const byte Roster = 0;

	private const float GuestInterval = 0.5f;

	private const float RemoveGraceSeconds = 5f;

	private const float FetchAgainSeconds = 5f;

	private const int InfoBatch = 12;

	private static readonly (string name, Func<DataManager, List<int>> get)[] IdLists = new (string, Func<DataManager, List<int>>)[9]
	{
		("imprisoned", (DataManager d) => d.Followers_Imprisoned_IDs),
		("dead ids", (DataManager d) => d.Followers_Dead_IDs),
		("elderly", (DataManager d) => d.Followers_Elderly_IDs),
		("on missionary", (DataManager d) => d.Followers_OnMissionary_IDs),
		("left in the dungeon", (DataManager d) => d.Followers_LeftInTheDungeon_IDs),
		("trait manipulating", (DataManager d) => d.Followers_TraitManipulating_IDs),
		("transitioning", (DataManager d) => d.Followers_Transitioning_IDs),
		("demons", (DataManager d) => d.Followers_Demons_IDs),
		("demon types", (DataManager d) => d.Followers_Demons_Types)
	};

	private static readonly (string name, Func<DataManager, List<FollowerInfo>> get)[] InfoLists = new (string, Func<DataManager, List<FollowerInfo>>)[5]
	{
		("followers", (DataManager d) => d.Followers),
		("dead", (DataManager d) => d.Followers_Dead),
		("dissented", (DataManager d) => d.Followers_Dissented),
		("possessed", (DataManager d) => d.Followers_Possessed),
		("recruits", (DataManager d) => d.Followers_Recruit)
	};

	private static ulong _sentHash;

	private static float _nextGuestTick;

	private static List<int>[] _pendingIdLists;

	private static readonly List<int>[] HostOrder = new List<int>[InfoLists.Length];

	private static readonly Dictionary<int, FollowerInfo>[] Received = NewReceived();

	private static readonly Dictionary<int, float> MissingSince = new Dictionary<int, float>();

	private static readonly Dictionary<long, float> FetchedAt = new Dictionary<long, float>();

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
		_pendingIdLists = null;
		for (int i = 0; i < HostOrder.Length; i++)
		{
			HostOrder[i] = null;
		}
		Dictionary<int, FollowerInfo>[] received = Received;
		for (int j = 0; j < received.Length; j++)
		{
			received[j].Clear();
		}
		MissingSince.Clear();
		FetchedAt.Clear();
	}

	private static Dictionary<int, FollowerInfo>[] NewReceived()
	{
		Dictionary<int, FollowerInfo>[] array = new Dictionary<int, FollowerInfo>[InfoLists.Length];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = new Dictionary<int, FollowerInfo>();
		}
		return array;
	}

	public static void Register()
	{
		MpSession.Register(MsgId.FollowerRoster, OnRoster);
		MpSession.Register(MsgId.FollowerFetch, OnFetch);
		MpSession.Register(MsgId.FollowerInfos, OnInfos);
		MpSession.OnTick += GuestTick;
		MpSession.OnStopped += () =>
		{
			_sentHash = 0uL;
			_pendingIdLists = null;
			for (int i = 0; i < HostOrder.Length; i++)
			{
				HostOrder[i] = null;
			}
			Dictionary<int, FollowerInfo>[] received = Received;
			for (int j = 0; j < received.Length; j++)
			{
				received[j].Clear();
			}
			MissingSince.Clear();
			FetchedAt.Clear();
		};
	}

	public static bool HostHas(int id)
	{
		if (HostOrder[0] != null)
		{
			return HostOrder[0].Contains(id);
		}
		return true;
	}

	public static void HostTick(DataManager data, bool full)
	{
		ulong num = 14695981039346656037uL;
		for (int i = 0; i < IdLists.Length; i++)
		{
			num = Mix(num, (uint)i, IdLists[i].get(data));
		}
		for (int j = 0; j < InfoLists.Length; j++)
		{
			num = Mix(num, (uint)(256 + j), Ids(InfoLists[j].get(data)));
		}
		if (!full && num == _sentHash)
		{
			return;
		}
		_sentHash = num;
		MpSession.Send(MsgId.FollowerRoster, (NetWriter w) =>
		{
			w.WriteByte((byte)IdLists.Length);
			(string, Func<DataManager, List<int>>)[] idLists = IdLists;
			for (int k = 0; k < idLists.Length; k++)
			{
				Func<DataManager, List<int>> item = idLists[k].Item2;
				WriteIds(w, item(data));
			}
			w.WriteByte((byte)InfoLists.Length);
			(string, Func<DataManager, List<FollowerInfo>>)[] infoLists = InfoLists;
			for (int k = 0; k < infoLists.Length; k++)
			{
				Func<DataManager, List<FollowerInfo>> item2 = infoLists[k].Item2;
				WriteIds(w, Ids(item2(data)));
			}
		}, reliable: true);
		if (full)
		{
			Diagnostics.Count("roster-full");
		}
	}

	private static void OnRoster(NetReader reader)
	{
		List<int>[] array = new List<int>[reader.ReadByte()];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = ReadIds(reader);
		}
		List<int>[] array2 = new List<int>[reader.ReadByte()];
		for (int j = 0; j < array2.Length; j++)
		{
			array2[j] = ReadIds(reader);
		}
		if (!MpSession.IsClient || !MpSession.Connected || !InSyncedLocation)
		{
			return;
		}
		DataManager instance = DataManager.Instance;
		if (instance == null)
		{
			return;
		}
		_pendingIdLists = array;
		for (int k = 0; k < InfoLists.Length && k < array2.Length; k++)
		{
			HostOrder[k] = array2[k];
		}
		List<(byte, int)> list = new List<(byte, int)>();
		HashSet<int> hashSet = new HashSet<int>(HostOrder[0]);
		foreach (int item in HostOrder[0])
		{
			if (Find(instance.Followers, item) == null)
			{
				list.Add((0, item));
			}
		}
		foreach (FollowerInfo follower in instance.Followers)
		{
			if (hashSet.Contains(follower.ID))
			{
				MissingSince.Remove(follower.ID);
			}
			else if (!MissingSince.ContainsKey(follower.ID))
			{
				MissingSince[follower.ID] = Time.unscaledTime;
			}
		}
		for (int l = 1; l < InfoLists.Length; l++)
		{
			foreach (int item2 in Rebuild(instance, l))
			{
				list.Add(((byte)l, item2));
			}
		}
		Fetch(list);
	}

	private static void GuestTick()
	{
		if (!MpSession.IsClient || !MpSession.Connected || Time.unscaledTime < _nextGuestTick)
		{
			return;
		}
		_nextGuestTick = Time.unscaledTime + 0.5f;
		DataManager instance = DataManager.Instance;
		if (instance == null)
		{
			return;
		}
		if (!InSyncedLocation)
		{
			_pendingIdLists = null;
			for (int i = 0; i < HostOrder.Length; i++)
			{
				HostOrder[i] = null;
			}
			MissingSince.Clear();
		}
		else
		{
			if (RitualSync.Active)
			{
				return;
			}
			if (_pendingIdLists != null)
			{
				for (int j = 0; j < IdLists.Length && j < _pendingIdLists.Length; j++)
				{
					List<int> list = IdLists[j].get(instance);
					if (list != null && !Same(list, _pendingIdLists[j]))
					{
						list.Clear();
						list.AddRange(_pendingIdLists[j]);
					}
				}
				_pendingIdLists = null;
			}
			if (MissingSince.Count == 0)
			{
				return;
			}
			List<int> list2 = new List<int>();
			foreach (KeyValuePair<int, float> item in MissingSince)
			{
				if (Time.unscaledTime - item.Value >= 5f)
				{
					list2.Add(item.Key);
				}
			}
			foreach (int item2 in list2)
			{
				MissingSince.Remove(item2);
				if (!HostHas(item2))
				{
					Remove(instance, item2);
				}
			}
		}
	}

	private static IEnumerable<int> Rebuild(DataManager data, int list)
	{
		List<int> list2 = HostOrder[list];
		List<FollowerInfo> list3 = InfoLists[list].get(data);
		List<int> list4 = new List<int>();
		if (list2 == null || list3 == null)
		{
			return list4;
		}
		Dictionary<int, FollowerInfo> dictionary = new Dictionary<int, FollowerInfo>();
		foreach (FollowerInfo item in list3)
		{
			if (item != null)
			{
				dictionary[item.ID] = item;
			}
		}
		foreach (KeyValuePair<int, FollowerInfo> item2 in Received[list])
		{
			dictionary[item2.Key] = item2.Value;
		}
		List<FollowerInfo> list5 = new List<FollowerInfo>(list2.Count);
		foreach (int item3 in list2)
		{
			if (dictionary.TryGetValue(item3, out var value))
			{
				list5.Add(value);
			}
			else
			{
				list4.Add(item3);
			}
		}
		Received[list].Clear();
		if (Same(Ids(list3), Ids(list5)))
		{
			return list4;
		}
		list3.Clear();
		list3.AddRange(list5);
		if (list == 4)
		{
			PruneStaleRecruitObjects(list3);
		}
		MpLog.Info(string.Format("{0} list now matches {1}'s ({2}{3})", InfoLists[list].name, MpSession.PeerName, list5.Count, (list4.Count > 0) ? $", {list4.Count} still on the way" : ""));
		return list4;
	}

	/// <summary>
	/// BUG-14: Destroy any live FollowerRecruit GameObjects whose ID is no longer in DataManager.Followers_Recruit
	/// so Guest cannot interact with a ghost recruit and NRE inside FollowerManager.RecruitFollower.
	/// </summary>
	internal static void PruneStaleRecruitObjects(List<FollowerInfo> validRecruits)
	{
		try
		{
			HashSet<int> validIds = new HashSet<int>();
			if (validRecruits != null)
			{
				foreach (FollowerInfo r in validRecruits)
				{
					if (r != null)
					{
						validIds.Add(r.ID);
					}
				}
			}
			FollowerRecruit[] recruits = UnityEngine.Object.FindObjectsOfType<FollowerRecruit>();
			foreach (FollowerRecruit fr in recruits)
			{
				if (fr == null)
				{
					continue;
				}
				int id = fr.Follower?.Brain?.Info?.ID ?? -1;
				if (id >= 0 && !validIds.Contains(id))
				{
					ClearLocalInteractorTarget(fr);
					UnityEngine.Object.Destroy(fr.gameObject);
					MpLog.Info($"destroyed stale FollowerRecruit object for follower {id}");
				}
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("pruning stale FollowerRecruit objects: " + ex.Message);
		}
	}

	internal static void ClearLocalInteractorTarget(Interaction target)
	{
		if (target == null || PlayerFarming.players == null)
		{
			return;
		}
		foreach (PlayerFarming p in PlayerFarming.players)
		{
			if (p?.interactor == null)
			{
				continue;
			}
			if (p.interactor.CurrentInteraction == target || p.interactor.PreviousInteraction == target)
			{
				try
				{
					target.EndIndicateHighlighted(p);
				}
				catch
				{
				}
				if (p.interactor.CurrentInteraction == target)
				{
					p.interactor.CurrentInteraction = null;
				}
				if (p.interactor.PreviousInteraction == target)
				{
					p.interactor.PreviousInteraction = null;
				}
			}
		}
	}

	private static void Fetch(List<(byte list, int id)> wanted)
	{
		float unscaledTime = Time.unscaledTime;
		Dictionary<byte, List<int>> asks = new Dictionary<byte, List<int>>();
		foreach (var item3 in wanted)
		{
			byte item = item3.list;
			int item2 = item3.id;
			long key = (long)(((ulong)item << 32) | (uint)item2);
			if (!FetchedAt.TryGetValue(key, out var value) || !(unscaledTime - value < 5f))
			{
				FetchedAt[key] = unscaledTime;
				if (!asks.TryGetValue(item, out var value2))
				{
					value2 = (asks[item] = new List<int>());
				}
				value2.Add(item2);
			}
		}
		if (asks.Count == 0)
		{
			return;
		}
		MpSession.Send(MsgId.FollowerFetch, (NetWriter w) =>
		{
			w.WriteByte((byte)asks.Count);
			foreach (KeyValuePair<byte, List<int>> item4 in asks)
			{
				w.WriteByte(item4.Key);
				WriteIds(w, item4.Value);
			}
		}, reliable: true);
	}

	private static void OnFetch(NetReader reader)
	{
		List<(byte, List<int>)> list = new List<(byte, List<int>)>();
		byte b = reader.ReadByte();
		for (int i = 0; i < b; i++)
		{
			list.Add((reader.ReadByte(), ReadIds(reader)));
		}
		if (!MpSession.IsHost || !MpSession.Connected)
		{
			return;
		}
		DataManager instance = DataManager.Instance;
		if (instance == null)
		{
			return;
		}
		foreach (var (list2, list3) in list)
		{
			if (list2 >= InfoLists.Length)
			{
				continue;
			}
			List<FollowerInfo> list4 = InfoLists[list2].get(instance);
			List<byte[]> list5 = new List<byte[]>();
			foreach (int item in list3)
			{
				FollowerInfo followerInfo = Find(list4, item);
				if (followerInfo != null)
				{
					try
					{
						list5.Add(MessagePackSerializer.Serialize(followerInfo, MPSerialization.options));
					}
					catch (Exception ex)
					{
						MpLog.Warn($"serialising follower {item} for {MpSession.PeerName}: {ex.Message}");
					}
				}
			}
			for (int j = 0; j < list5.Count; j += 12)
			{
				List<byte[]> slice = list5.GetRange(j, Mathf.Min(12, list5.Count - j));
				MpSession.Send(MsgId.FollowerInfos, (NetWriter w) =>
				{
					w.WriteByte(list2);
					w.WriteByte((byte)slice.Count);
					foreach (byte[] item2 in slice)
					{
						w.WriteBytes(item2, 0, item2.Length);
					}
				}, reliable: true);
			}
			MpLog.Info($"sent {list5.Count} of {list3.Count} {InfoLists[list2].name} {MpSession.PeerName} was missing");
		}
	}

	private static void OnInfos(NetReader reader)
	{
		byte b = reader.ReadByte();
		byte b2 = reader.ReadByte();
		List<FollowerInfo> list = new List<FollowerInfo>(b2);
		for (int i = 0; i < b2; i++)
		{
			byte[] array = reader.ReadBytes();
			try
			{
				FollowerInfo followerInfo = MessagePackSerializer.Deserialize<FollowerInfo>(array, MPSerialization.options);
				if (followerInfo != null)
				{
					list.Add(followerInfo);
				}
			}
			catch (Exception ex)
			{
				MpLog.Warn("reading a follower from the host: " + ex.Message);
			}
		}
		if (!MpSession.IsClient || !MpSession.Connected || b >= InfoLists.Length)
		{
			return;
		}
		DataManager instance = DataManager.Instance;
		if (instance == null)
		{
			return;
		}
		if (b == 0)
		{
			foreach (FollowerInfo item in list)
			{
				Create(item);
			}
			return;
		}
		foreach (FollowerInfo item2 in list)
		{
			Received[b][item2.ID] = item2;
		}
		Rebuild(instance, b);
	}

	public static void Create(FollowerInfo info)
	{
		DataManager instance = DataManager.Instance;
		if (info == null || instance == null || Find(instance.Followers, info.ID) != null || !HostHas(info.ID))
		{
			return;
		}
		MissingSince.Remove(info.ID);
		InteractSync.Replaying = true;
		try
		{
			FollowerManager.RemoveRecruit(info.ID);
			PruneStaleRecruitObjects(instance.Followers_Recruit);
			// BUG-14: Guard against KeyNotFoundException: 'Base' when Guest is in Church, DoorRoom,
			// or Main Menu during rejoin (LocationManagers does not contain info.Location / Base).
			bool canSpawnNow = LocationManager.LocationManagers != null
				&& LocationManager.LocationManagers.ContainsKey(info.Location)
				&& LocationManager.LocationManagers.ContainsKey(FollowerLocation.Base)
				&& Slots.InPlayableScene;
			if (!canSpawnNow)
			{
				instance.Followers.Add(info);
				instance.Followers.Sort((FollowerInfo a, FollowerInfo b) => a.ID.CompareTo(b.ID));
				FollowerManager.TryAddUniqueFollower(info.ID);
				MpLog.Info($"{info.Name} ({info.ID}) added to cult roster from {MpSession.PeerName} (deferred physical spawn until {info.Location} is active)");
				return;
			}
			FollowerManager.CreateNewFollower(info, info.LastPosition);
			MpLog.Info($"{info.Name} ({info.ID}) joined from {MpSession.PeerName}'s roster");
		}
		catch (Exception ex)
		{
			bool flag = Find(instance.Followers, info.ID) != null;
			MpLog.Warn(string.Format("spawning {0} ({1}) from {2}'s roster: {3}{4}", info.Name, info.ID, MpSession.PeerName, ex.Message, flag ? "; kept in the cult list, shown after the next door" : ""));
		}
		finally
		{
			InteractSync.Replaying = false;
		}
	}

	public static void RemoveNow(int id, string why)
	{
		DataManager instance = DataManager.Instance;
		if (instance != null && Find(instance.Followers, id) != null)
		{
			MissingSince.Remove(id);
			MpLog.Info($"follower {id} {why} on {MpSession.PeerName}'s side");
			Remove(instance, id);
		}
	}

	private static void Remove(DataManager data, int id)
	{
		FollowerInfo followerInfo = Find(data.Followers, id);
		if (followerInfo == null)
		{
			return;
		}
		Follower follower = FollowerManager.FindFollowerByID(id);
		if (follower != null)
		{
			FollowerCommandSync.AbortLocalInteractionIfTarget(follower);
		}
		InteractSync.Replaying = true;
		try
		{
			FollowerManager.RemoveFollowerBrain(id);
			if (follower != null && follower.gameObject != null)
			{
				UnityEngine.Object.Destroy(follower.gameObject);
			}
			MpLog.Info($"{followerInfo.Name} ({id}) is no longer in {MpSession.PeerName}'s cult; removed here");
		}
		catch (Exception ex)
		{
			MpLog.Warn($"removing {followerInfo.Name} ({id}) to match {MpSession.PeerName}: {ex.Message}");
		}
		finally
		{
			InteractSync.Replaying = false;
		}
	}

	private static FollowerInfo Find(List<FollowerInfo> list, int id)
	{
		if (list == null)
		{
			return null;
		}
		foreach (FollowerInfo item in list)
		{
			if (item != null && item.ID == id)
			{
				return item;
			}
		}
		return null;
	}

	private static List<int> Ids(List<FollowerInfo> list)
	{
		List<int> list2 = new List<int>(list?.Count ?? 0);
		if (list == null)
		{
			return list2;
		}
		foreach (FollowerInfo item in list)
		{
			if (item != null)
			{
				list2.Add(item.ID);
			}
		}
		return list2;
	}

	private static bool Same(List<int> a, List<int> b)
	{
		if (a.Count != b.Count)
		{
			return false;
		}
		for (int i = 0; i < a.Count; i++)
		{
			if (a[i] != b[i])
			{
				return false;
			}
		}
		return true;
	}

	private static ulong Mix(ulong hash, uint tag, List<int> ids)
	{
		hash = (hash ^ tag) * 1099511628211L;
		if (ids == null)
		{
			return hash;
		}
		foreach (int id in ids)
		{
			hash = (hash ^ (uint)id) * 1099511628211L;
		}
		return (hash ^ (uint)ids.Count) * 1099511628211L;
	}

	private static void WriteIds(NetWriter writer, List<int> ids)
	{
		int num = ((ids != null) ? Mathf.Min(ids.Count, 65535) : 0);
		writer.WriteUShort((ushort)num);
		for (int i = 0; i < num; i++)
		{
			writer.WriteInt(ids[i]);
		}
	}

	private static List<int> ReadIds(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		List<int> list = new List<int>(num);
		for (int i = 0; i < num; i++)
		{
			list.Add(reader.ReadInt());
		}
		return list;
	}
}
