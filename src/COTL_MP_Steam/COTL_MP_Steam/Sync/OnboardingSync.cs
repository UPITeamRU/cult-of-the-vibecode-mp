using System;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class OnboardingSync
{
	private const float IdleInterval = 2f;

	private const float WatchSeconds = 3f;

	private static FieldInfo[] _fields;

	private static Onboarding _watched;

	private static readonly Dictionary<string, bool> Sent = new Dictionary<string, bool>();

	private static readonly Dictionary<string, bool> Wanted = new Dictionary<string, bool>();

	private static float _next;

	private static float _watchUntil;

	public static void Register()
	{
		MpSession.Register(MsgId.Onboarding, OnState);
		MpSession.OnTick += Tick;
		Listen(on: true);
		MpSession.OnStopped += () =>
		{
			Listen(on: false);
			_watched = null;
			_watchUntil = 0f;
			Sent.Clear();
			Wanted.Clear();
		};
	}

	private static void WakeUp()
	{
		_watchUntil = Time.unscaledTime + 3f;
	}

	private static void OnGroupCompleted(string groupId)
	{
		WakeUp();
	}

	private static void OnRecruit()
	{
		WakeUp();
	}

	private static void OnRitualUnlocked()
	{
		WakeUp();
	}

	private static void OnStructure(StructuresData structure)
	{
		WakeUp();
	}

	private static void Listen(bool on)
	{
		if (on)
		{
			ObjectiveManager.OnObjectiveGroupCompleted = (Action<string>)Delegate.Combine(ObjectiveManager.OnObjectiveGroupCompleted, new Action<string>(OnGroupCompleted));
			FollowerRecruit.OnNewRecruit = (Action)Delegate.Combine(FollowerRecruit.OnNewRecruit, new Action(OnRecruit));
			DoctrineController.OnUnlockedFirstRitual = (Action)Delegate.Combine(DoctrineController.OnUnlockedFirstRitual, new Action(OnRitualUnlocked));
			StructureManager.OnStructureAdded = (StructureManager.StructureChanged)Delegate.Combine(StructureManager.OnStructureAdded, new StructureManager.StructureChanged(OnStructure));
		}
		else
		{
			ObjectiveManager.OnObjectiveGroupCompleted = (Action<string>)Delegate.Remove(ObjectiveManager.OnObjectiveGroupCompleted, new Action<string>(OnGroupCompleted));
			FollowerRecruit.OnNewRecruit = (Action)Delegate.Remove(FollowerRecruit.OnNewRecruit, new Action(OnRecruit));
			DoctrineController.OnUnlockedFirstRitual = (Action)Delegate.Remove(DoctrineController.OnUnlockedFirstRitual, new Action(OnRitualUnlocked));
			StructureManager.OnStructureAdded = (StructureManager.StructureChanged)Delegate.Remove(StructureManager.OnStructureAdded, new StructureManager.StructureChanged(OnStructure));
		}
	}

	private static FieldInfo[] Fields()
	{
		if (_fields != null)
		{
			return _fields;
		}
		List<FieldInfo> list = new List<FieldInfo>();
		FieldInfo[] fields = typeof(Onboarding).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
		foreach (FieldInfo fieldInfo in fields)
		{
			if (fieldInfo.FieldType == typeof(GameObject))
			{
				list.Add(fieldInfo);
			}
		}
		_fields = list.ToArray();
		return _fields;
	}

	private static GameObject Owned(Onboarding onboarding, FieldInfo field)
	{
		GameObject gameObject = field.GetValue(onboarding) as GameObject;
		if (gameObject == null)
		{
			return null;
		}
		if (!gameObject.transform.IsChildOf(onboarding.transform))
		{
			return null;
		}
		return gameObject;
	}

	private static void Tick()
	{
		if (!MpSession.Connected)
		{
			return;
		}
		float unscaledTime = Time.unscaledTime;
		if (unscaledTime >= _watchUntil && unscaledTime < _next)
		{
			return;
		}
		_next = unscaledTime + 2f;
		Onboarding instance = Onboarding.Instance;
		if (!(instance == null))
		{
			if (instance != _watched)
			{
				_watched = instance;
				Sent.Clear();
			}
			if (MpSession.IsHost)
			{
				HostBroadcast(instance);
			}
			else
			{
				Apply(instance);
			}
		}
	}

	private static void HostBroadcast(Onboarding onboarding)
	{
		List<KeyValuePair<string, bool>> changes = new List<KeyValuePair<string, bool>>();
		FieldInfo[] array = Fields();
		foreach (FieldInfo fieldInfo in array)
		{
			GameObject gameObject = Owned(onboarding, fieldInfo);
			if (!(gameObject == null))
			{
				bool activeSelf = gameObject.activeSelf;
				if (!Sent.TryGetValue(fieldInfo.Name, out var value) || value != activeSelf)
				{
					Sent[fieldInfo.Name] = activeSelf;
					changes.Add(new KeyValuePair<string, bool>(fieldInfo.Name, activeSelf));
				}
			}
		}
		if (changes.Count == 0)
		{
			return;
		}
		MpSession.Send(MsgId.Onboarding, (NetWriter w) =>
		{
			w.WriteUShort((ushort)changes.Count);
			foreach (KeyValuePair<string, bool> item in changes)
			{
				w.WriteString(item.Key);
				w.WriteBool(item.Value);
			}
		}, reliable: true);
		foreach (KeyValuePair<string, bool> item2 in changes)
		{
			if (item2.Value)
			{
				MpLog.Info("story visitor " + item2.Key + " is here; sending it to " + MpSession.PeerName);
			}
		}
	}

	private static void OnState(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		for (int i = 0; i < num; i++)
		{
			string key = reader.ReadString();
			bool value = reader.ReadBool();
			if (MpSession.IsClient)
			{
				Wanted[key] = value;
			}
		}
		Onboarding instance = Onboarding.Instance;
		if (instance != null)
		{
			Apply(instance);
		}
	}

	private static void Apply(Onboarding onboarding)
	{
		if (Wanted.Count == 0)
		{
			return;
		}
		FieldInfo[] array = Fields();
		foreach (FieldInfo fieldInfo in array)
		{
			if (!Wanted.TryGetValue(fieldInfo.Name, out var value))
			{
				continue;
			}
			GameObject gameObject = Owned(onboarding, fieldInfo);
			if (!(gameObject == null) && gameObject.activeSelf != value)
			{
				gameObject.SetActive(value);
				if (value)
				{
					MpLog.Info("story visitor " + fieldInfo.Name + " arrived on the host; showing ours");
				}
			}
		}
	}
}
