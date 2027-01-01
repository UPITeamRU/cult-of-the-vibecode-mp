using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using Data.Serialization;
using HarmonyLib;
using MessagePack;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class ObjectiveSync
{
	private const float Interval = 2f;

	private const float FullSeconds = 30f;

	private const float AttentionInterval = 0.5f;

	private const float AttentionFullSeconds = 10f;

	private const byte InActive = 0;

	private const byte InCompleted = 1;

	private const byte InFailed = 2;

	private static readonly FieldInfo AddedEvent = AccessTools.Field(typeof(ObjectiveManager), "OnObjectiveAdded");

	private static readonly FieldInfo UpdatedEvent = AccessTools.Field(typeof(ObjectiveManager), "OnObjectiveUpdated");

	private static readonly FieldInfo CompletedEvent = AccessTools.Field(typeof(ObjectiveManager), "OnObjectiveCompleted");

	private static readonly FieldInfo FailedEvent = AccessTools.Field(typeof(ObjectiveManager), "OnObjectiveFailed");

	private static readonly FieldInfo RemovedEvent = AccessTools.Field(typeof(ObjectiveManager), "OnObjectiveRemoved");

	private static readonly Dictionary<Type, List<MemberInfo>> KeyedMembers = new Dictionary<Type, List<MemberInfo>>();

	private static ulong _lastHash;

	private static float _next;

	private static float _nextFull;

	private static List<byte[]>[] _pending;

	private static string _lastAttention;

	private static float _nextAttention;

	private static float _nextAttentionFull;

	private static float _nextNotice;

	public static bool GuestHolds => GuestMirror.BaseSimulationSuppressed;

	public static void Register()
	{
		MpSession.Register(MsgId.Objectives, OnObjectives);
		MpSession.Register(MsgId.FollowerAttention, OnAttention);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			_lastHash = 0uL;
			_next = 0f;
			_nextFull = 0f;
			_pending = null;
			_lastAttention = null;
			_nextAttention = 0f;
			_nextAttentionFull = 0f;
		};
	}

	private static void Tick()
	{
		if (MpSession.Connected)
		{
			if (MpSession.IsHost)
			{
				HostObjectives();
				HostAttention();
			}
			else if (_pending != null && GuestHolds)
			{
				ApplyPending();
			}
		}
	}

	private static void HostObjectives()
	{
		float unscaledTime = Time.unscaledTime;
		if (unscaledTime < _next)
		{
			return;
		}
		_next = unscaledTime + 2f;
		DataManager instance = DataManager.Instance;
		if (instance?.Objectives == null)
		{
			return;
		}
		List<byte[]>[] lists = new List<byte[]>[3]
		{
			Pack(instance.Objectives),
			Pack(instance.CompletedObjectives),
			Pack(instance.FailedObjectives)
		};
		ulong num = 14695981039346656037uL;
		List<byte[]>[] array = lists;
		foreach (List<byte[]> list in array)
		{
			num = (num ^ (ulong)list.Count) * 1099511628211L;
			foreach (byte[] item in list)
			{
				foreach (byte b in item)
				{
					num = (num ^ b) * 1099511628211L;
				}
			}
		}
		bool flag = unscaledTime >= _nextFull;
		if (!flag && num == _lastHash)
		{
			return;
		}
		if (flag)
		{
			_nextFull = unscaledTime + 30f;
		}
		bool flag2 = num != _lastHash;
		_lastHash = num;
		MpSession.Send(MsgId.Objectives, (NetWriter w) =>
		{
			List<byte[]>[] array2 = lists;
			foreach (List<byte[]> list2 in array2)
			{
				w.WriteUShort((ushort)list2.Count);
				foreach (byte[] item2 in list2)
				{
					w.WriteBytes(item2, 0, item2.Length);
				}
			}
		}, reliable: true);
		if (flag2)
		{
			MpLog.Info($"objectives sent to {MpSession.PeerName}: {lists[0].Count} active, {lists[1].Count} done, {lists[2].Count} failed");
		}
	}

	private static List<byte[]> Pack(List<ObjectivesData> source)
	{
		List<byte[]> list = new List<byte[]>();
		if (source == null)
		{
			return list;
		}
		foreach (ObjectivesData item in source)
		{
			if (item != null)
			{
				byte[] array = Serialize(item);
				if (array != null)
				{
					list.Add(array);
				}
			}
		}
		return list;
	}

	private static byte[] Serialize(ObjectivesData objective)
	{
		try
		{
			return MessagePackSerializer.Serialize(objective, MPSerialization.options);
		}
		catch (Exception ex)
		{
			MpLog.Warn($"serialising objective {objective.ID}: {ex.Message}");
			return null;
		}
	}

	private static ObjectivesData Deserialize(byte[] payload)
	{
		try
		{
			return MessagePackSerializer.Deserialize<ObjectivesData>(payload, MPSerialization.options);
		}
		catch (Exception ex)
		{
			MpLog.Warn("reading a host objective: " + ex.Message);
			return null;
		}
	}

	private static void OnObjectives(NetReader reader)
	{
		List<byte[]>[] array = new List<byte[]>[3];
		for (int i = 0; i < array.Length; i++)
		{
			ushort num = reader.ReadUShort();
			array[i] = new List<byte[]>(num);
			for (int j = 0; j < num; j++)
			{
				array[i].Add(reader.ReadBytes());
			}
		}
		if (MpSession.IsClient)
		{
			_pending = array;
			if (GuestHolds)
			{
				ApplyPending();
			}
		}
	}

	private static void ApplyPending()
	{
		List<byte[]>[] pending = _pending;
		_pending = null;
		DataManager instance = DataManager.Instance;
		if (pending == null || instance?.Objectives == null)
		{
			return;
		}
		try
		{
			Apply(instance, pending);
		}
		catch (Exception ex)
		{
			MpLog.Warn("applying the host's objectives: " + ex.Message);
		}
	}

	private static void Apply(DataManager data, List<byte[]>[] lists)
	{
		Dictionary<int, KeyValuePair<ObjectivesData, byte>> dictionary = new Dictionary<int, KeyValuePair<ObjectivesData, byte>>();
		Index(dictionary, data.Objectives, 0);
		Index(dictionary, data.CompletedObjectives, 1);
		Index(dictionary, data.FailedObjectives, 2);
		List<ObjectivesData>[] array = new List<ObjectivesData>[3]
		{
			new List<ObjectivesData>(),
			new List<ObjectivesData>(),
			new List<ObjectivesData>()
		};
		List<ObjectivesData> list = new List<ObjectivesData>();
		List<ObjectivesData> list2 = new List<ObjectivesData>();
		List<ObjectivesData> list3 = new List<ObjectivesData>();
		List<ObjectivesData> list4 = new List<ObjectivesData>();
		HashSet<int> hashSet = new HashSet<int>();
		for (byte b = 0; b < 3; b++)
		{
			foreach (byte[] item in lists[b])
			{
				ObjectivesData objectivesData = Deserialize(item);
				if (objectivesData == null || !hashSet.Add(objectivesData.ID))
				{
					continue;
				}
				ObjectivesData objectivesData2;
				if (dictionary.TryGetValue(objectivesData.ID, out var value) && value.Key.GetType() == objectivesData.GetType())
				{
					objectivesData2 = value.Key;
					if (!SameBytes(Serialize(objectivesData2), item))
					{
						CopyKeyed(objectivesData, objectivesData2);
						list2.Add(objectivesData2);
					}
					if (value.Value == 0 && b == 1)
					{
						list3.Add(objectivesData2);
					}
					else if (value.Value == 0 && b == 2)
					{
						list4.Add(objectivesData2);
					}
				}
				else
				{
					objectivesData2 = objectivesData;
					if (b == 0)
					{
						objectivesData2.Init(initialAssigning: false);
						ObjectivesData objectivesData3 = Deserialize(item);
						if (objectivesData3 != null)
						{
							CopyKeyed(objectivesData3, objectivesData2);
						}
						list.Add(objectivesData2);
					}
				}
				array[b].Add(objectivesData2);
			}
		}
		List<ObjectivesData> list5 = new List<ObjectivesData>();
		foreach (KeyValuePair<int, KeyValuePair<ObjectivesData, byte>> item2 in dictionary)
		{
			if (!hashSet.Contains(item2.Key))
			{
				list5.Add(item2.Value.Key);
			}
		}
		if (list.Count == 0 && list2.Count == 0 && list5.Count == 0 && list3.Count == 0 && list4.Count == 0)
		{
			return;
		}
		Replace(data.Objectives, array[0]);
		Replace(data.CompletedObjectives, array[1]);
		Replace(data.FailedObjectives, array[2]);
		foreach (ObjectivesData item3 in list)
		{
			Fire(AddedEvent, item3);
			if (!ObjectiveManager.AnyTracked() || item3.AutoTrack || item3.ExpireTimestamp != -1f)
			{
				ObjectiveManager.TrackGroup(item3.UniqueGroupID);
			}
		}
		foreach (ObjectivesData item4 in list2)
		{
			Fire(UpdatedEvent, item4);
		}
		foreach (ObjectivesData item5 in list3)
		{
			Fire(CompletedEvent, item5);
		}
		foreach (ObjectivesData item6 in list4)
		{
			Fire(FailedEvent, item6);
		}
		HashSet<string> hashSet2 = new HashSet<string>();
		foreach (ObjectivesData item7 in list5)
		{
			Fire(RemovedEvent, item7);
			if (!string.IsNullOrEmpty(item7.UniqueGroupID))
			{
				hashSet2.Add(item7.UniqueGroupID);
			}
		}
		foreach (string item8 in hashSet2)
		{
			if (ObjectiveManager.GetAllObjectivesOfGroup(item8).Count <= 0 && ObjectiveManager.IsTracked(item8))
			{
				ObjectiveManager.UntrackGroup(item8);
			}
		}
		MpLog.Info($"objectives from the host: {array[0].Count} active ({list.Count} new, {list2.Count} changed, {list3.Count} done, {list4.Count} failed, {list5.Count} gone)");
	}

	private static void Index(Dictionary<int, KeyValuePair<ObjectivesData, byte>> map, List<ObjectivesData> list, byte slot)
	{
		if (list == null)
		{
			return;
		}
		foreach (ObjectivesData item in list)
		{
			if (item != null && !map.ContainsKey(item.ID))
			{
				map[item.ID] = new KeyValuePair<ObjectivesData, byte>(item, slot);
			}
		}
	}

	private static void Replace(List<ObjectivesData> list, List<ObjectivesData> items)
	{
		if (list != null)
		{
			list.Clear();
			list.AddRange(items);
		}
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

	private static void Fire(FieldInfo field, ObjectivesData objective)
	{
		if (field == null)
		{
			return;
		}
		ObjectiveManager.InvokeOrQueue(() =>
		{
			try
			{
				(field.GetValue(null) as ObjectiveManager.ObjectiveUpdated)?.Invoke(objective);
			}
			catch (Exception ex)
			{
				MpLog.Warn($"showing objective {objective.ID}: {ex.Message}");
			}
		});
	}

	public static void ShowUpdated(ObjectivesData objective)
	{
		if (objective != null)
		{
			Fire(UpdatedEvent, objective);
		}
	}

	private static List<MemberInfo> Keyed(Type type)
	{
		if (KeyedMembers.TryGetValue(type, out var value))
		{
			return value;
		}
		value = new List<MemberInfo>();
		Type type2 = type;
		while (type2 != null && type2 != typeof(object))
		{
			FieldInfo[] fields = type2.GetFields(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			foreach (FieldInfo fieldInfo in fields)
			{
				if (!fieldInfo.IsInitOnly && fieldInfo.GetCustomAttribute<KeyAttribute>() != null)
				{
					value.Add(fieldInfo);
				}
			}
			PropertyInfo[] properties = type2.GetProperties(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			foreach (PropertyInfo propertyInfo in properties)
			{
				if (propertyInfo.CanRead && propertyInfo.CanWrite && propertyInfo.GetIndexParameters().Length == 0 && propertyInfo.GetCustomAttribute<KeyAttribute>() != null)
				{
					value.Add(propertyInfo);
				}
			}
			type2 = type2.BaseType;
		}
		KeyedMembers[type] = value;
		return value;
	}

	private static void CopyKeyed(ObjectivesData source, ObjectivesData target)
	{
		if (source == target)
		{
			return;
		}
		foreach (MemberInfo item in Keyed(target.GetType()))
		{
			try
			{
				if (item is FieldInfo fieldInfo)
				{
					fieldInfo.SetValue(target, fieldInfo.GetValue(source));
				}
				else if (item is PropertyInfo propertyInfo)
				{
					propertyInfo.SetValue(target, propertyInfo.GetValue(source));
				}
			}
			catch (Exception ex)
			{
				MpLog.Warn($"copying {item.Name} of objective {target.ID}: {ex.Message}");
			}
		}
	}

	private static void HostAttention()
	{
		float unscaledTime = Time.unscaledTime;
		if (unscaledTime < _nextAttention)
		{
			return;
		}
		_nextAttention = unscaledTime + 0.5f;
		List<KeyValuePair<int, FollowerTask_GetAttention>> asking = new List<KeyValuePair<int, FollowerTask_GetAttention>>();
		foreach (FollowerBrain allBrain in FollowerBrain.AllBrains)
		{
			if (allBrain?.Info != null && allBrain.CurrentTask is FollowerTask_GetAttention value)
			{
				asking.Add(new KeyValuePair<int, FollowerTask_GetAttention>(allBrain.Info.ID, value));
			}
		}
		asking.Sort((KeyValuePair<int, FollowerTask_GetAttention> a, KeyValuePair<int, FollowerTask_GetAttention> b) => a.Key.CompareTo(b.Key));
		StringBuilder stringBuilder = new StringBuilder();
		foreach (KeyValuePair<int, FollowerTask_GetAttention> item in asking)
		{
			stringBuilder.Append(item.Key).Append(':').Append((int)item.Value.ComplaintType)
				.Append(';');
		}
		string text = stringBuilder.ToString();
		bool flag = unscaledTime >= _nextAttentionFull;
		if (!flag && text == _lastAttention)
		{
			return;
		}
		if (flag)
		{
			_nextAttentionFull = unscaledTime + 10f;
		}
		bool flag2 = text != _lastAttention;
		_lastAttention = text;
		MpSession.Send(MsgId.FollowerAttention, (NetWriter w) =>
		{
			w.WriteUShort((ushort)asking.Count);
			foreach (KeyValuePair<int, FollowerTask_GetAttention> item2 in asking)
			{
				w.WriteInt(item2.Key);
				w.WriteByte((byte)item2.Value.ComplaintType);
				w.WriteBool(item2.Value.CanGiveUp);
				w.WriteString(item2.Value.Term);
			}
		}, reliable: true);
		if (flag2)
		{
			MpLog.Info($"followers asking for attention: {asking.Count}; told {MpSession.PeerName}");
		}
	}

	private static void OnAttention(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		List<int> list = new List<int>(num);
		List<Follower.ComplaintType> list2 = new List<Follower.ComplaintType>(num);
		List<bool> list3 = new List<bool>(num);
		List<string> list4 = new List<string>(num);
		for (int i = 0; i < num; i++)
		{
			list.Add(reader.ReadInt());
			list2.Add((Follower.ComplaintType)reader.ReadByte());
			list3.Add(reader.ReadBool());
			list4.Add(reader.ReadString());
		}
		if (!MpSession.IsClient || !GuestHolds)
		{
			return;
		}
		HashSet<int> hashSet = new HashSet<int>(list);
		int num2 = 0;
		int num3 = 0;
		for (int j = 0; j < list.Count; j++)
		{
			Follower follower = FollowerManager.FindFollowerByID(list[j]);
			FollowerBrain followerBrain = follower?.Brain;
			if (followerBrain == null)
			{
				continue;
			}
			// Never steal FollowerTask_ManualControl while player is actively interacting with this follower!
			if (followerBrain.CurrentTaskType == FollowerTaskType.ManualControl || FollowerCommandSync.IsLocalTarget(follower))
			{
				continue;
			}
			if (!(followerBrain.CurrentTask is FollowerTask_GetAttention followerTask_GetAttention) || followerTask_GetAttention.ComplaintType != list2[j])
			{
				try
				{
					followerBrain.HardSwapToTask(new FollowerTask_GetAttention(list2[j], list3[j], list4[j] ?? ""));
					num2++;
				}
				catch (Exception ex)
				{
					MpLog.Warn($"follower {list[j]} asking for attention: {ex.Message}");
				}
			}
		}
		foreach (Follower follower in Follower.Followers)
		{
			FollowerBrain followerBrain2 = follower?.Brain;
			if (followerBrain2?.Info != null && !hashSet.Contains(followerBrain2.Info.ID) && GuestMirror.Mirrored(followerBrain2) && followerBrain2.CurrentTask is FollowerTask_GetAttention { ComplaintType: not Follower.ComplaintType.GiveOnboarding } && (!(follower.Interaction_FollowerInteraction != null) || !follower.Interaction_FollowerInteraction.Activated))
			{
				try
				{
					followerBrain2.CompleteCurrentTask();
					num3++;
				}
				catch (Exception ex2)
				{
					MpLog.Warn($"follower {followerBrain2.Info.ID} done asking for attention: {ex2.Message}");
				}
			}
		}
		if (num2 > 0 || num3 > 0)
		{
			MpLog.Info($"follower attention from the host: {num2} asking, {num3} stopped");
		}
	}

	public static bool WouldRefuseGuest(interaction_FollowerInteraction interaction)
	{
		if (!MpSession.IsClient || !MpSession.Connected || InteractSync.Replaying || interaction == null)
		{
			return false;
		}
		FollowerBrain followerBrain = (interaction.follower != null) ? interaction.follower.Brain : null;
		return followerBrain?.Info != null && HandsOutQuest(followerBrain);
	}

	public static bool GuestBeforeInteract(Interaction interaction, StateMachine state)
	{
		if (!MpSession.IsClient || !MpSession.Connected || InteractSync.Replaying)
		{
			return true;
		}
		if (!(interaction is interaction_FollowerInteraction interaction_FollowerInteraction2))
		{
			return true;
		}
		PlayerFarming local = Slots.Local;
		if (local == null || state == null || state.gameObject != local.gameObject)
		{
			return true;
		}
		FollowerBrain followerBrain = ((interaction_FollowerInteraction2.follower != null) ? interaction_FollowerInteraction2.follower.Brain : null);
		if (followerBrain?.Info == null || !HandsOutQuest(followerBrain))
		{
			return true;
		}
		if (Time.unscaledTime >= _nextNotice)
		{
			_nextNotice = Time.unscaledTime + 3f;
			MpSession.Say(MpSession.PeerName + " takes and hands in follower quests");
		}
		MpLog.Info($"refused a quest talk with follower {followerBrain.Info.ID} here; the host takes quests");
		return false;
	}

	private static bool HandsOutQuest(FollowerBrain brain)
	{
		if (brain.CurrentTask is FollowerTask_GetAttention { ComplaintType: var complaintType } && (complaintType == Follower.ComplaintType.GiveQuest || complaintType == Follower.ComplaintType.GiveOnboarding || complaintType == Follower.ComplaintType.CompletedQuest || complaintType == Follower.ComplaintType.FailedQuest))
		{
			return true;
		}
		List<ObjectivesData> list = DataManager.Instance?.Objectives;
		if (list == null)
		{
			return false;
		}
		int iD = brain.Info.ID;
		foreach (ObjectivesData item in list)
		{
			if (item is Objectives_TalkToFollower objectives_TalkToFollower)
			{
				if (objectives_TalkToFollower.TargetFollower == iD)
				{
					return true;
				}
				if (objectives_TalkToFollower.Follower == iD && string.IsNullOrEmpty(objectives_TalkToFollower.ResponseTerm))
				{
					return true;
				}
			}
		}
		return false;
	}
}
