using System.Collections.Generic;
using COTL_MP_Steam.Content;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class FollowerLookSync
{
	private const byte SendThemAll = 0;

	private const byte TheseLooks = 1;

	private const float Interval = 1.5f;

	private const int Batch = 12;

	private static readonly Dictionary<int, string> LastLook = new Dictionary<int, string>();

	private static float _nextPass;

	private static bool _mirroring;

	private static bool _toldThem;

	public static void Register()
	{
		MpSession.Register(MsgId.FollowerLook, OnMessage);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += Stop;
		SaveHandoff.OnWorldReceived += GuestAsksForThem;
	}

	private static void Stop()
	{
		LastLook.Clear();
		_nextPass = 0f;
		_toldThem = false;
		if (_mirroring)
		{
			_mirroring = false;
			TweakerLooks.Mirror(on: false);
			MpLog.Info("follower looks: your own are back");
		}
	}

	private static void GuestAsksForThem()
	{
		if (MpSession.IsClient && MpSession.Connected && TweakerContent.SupportsLooks && Features.On(Feature.FollowerLooks))
		{
			Arm();
			MpSession.Send(MsgId.FollowerLook, (NetWriter w) =>
			{
				w.WriteByte(0);
			}, reliable: true);
		}
	}

	private static void Arm()
	{
		if (!_mirroring)
		{
			_mirroring = true;
			TweakerLooks.Mirror(on: true);
			MpLog.Info("follower looks: showing the host's; your own are set aside until the session ends");
		}
	}

	private static void Tick()
	{
		if (!MpSession.IsHost || !MpSession.Connected || !TweakerContent.SupportsLooks || Time.unscaledTime < _nextPass)
		{
			return;
		}
		_nextPass = Time.unscaledTime + 1.5f;
		List<int> ids = new List<int>();
		List<string> looks = new List<string>();
		HashSet<int> hashSet = new HashSet<int>();
		foreach (int item in TweakerLooks.Ids())
		{
			hashSet.Add(item);
			string text = TweakerLooks.Look(item) ?? "";
			if (!LastLook.TryGetValue(item, out var value) || !(value == text))
			{
				LastLook[item] = text;
				ids.Add(item);
				looks.Add(text);
			}
		}
		List<int> list = null;
		foreach (KeyValuePair<int, string> item2 in LastLook)
		{
			if (item2.Value.Length != 0 && !hashSet.Contains(item2.Key))
			{
				if (list == null)
				{
					list = new List<int>();
				}
				list.Add(item2.Key);
			}
		}
		if (list != null)
		{
			foreach (int item3 in list)
			{
				LastLook[item3] = "";
				ids.Add(item3);
				looks.Add("");
			}
		}
		if (ids.Count == 0)
		{
			return;
		}
		int count;
		for (int i = 0; i < ids.Count; i += count)
		{
			int start = i;
			count = Mathf.Min(12, ids.Count - i);
			MpSession.Send(MsgId.FollowerLook, (NetWriter w) =>
			{
				w.WriteByte(1);
				w.WriteByte((byte)count);
				for (int j = start; j < start + count; j++)
				{
					w.WriteInt(ids[j]);
					w.WriteString(looks[j]);
				}
			}, reliable: true);
		}
		MpLog.Info($"follower looks: sent {ids.Count} to {MpSession.PeerName}");
	}

	private static void OnMessage(NetReader reader)
	{
		if (reader.ReadByte() == 0)
		{
			if (MpSession.IsHost)
			{
				LastLook.Clear();
				_nextPass = 0f;
			}
			return;
		}
		byte b = reader.ReadByte();
		int[] array = new int[b];
		string[] array2 = new string[b];
		for (int i = 0; i < b; i++)
		{
			array[i] = reader.ReadInt();
			array2[i] = reader.ReadString();
		}
		if (!MpSession.IsClient || !MpSession.Connected)
		{
			return;
		}
		if (!TweakerContent.SupportsLooks)
		{
			if (!_toldThem)
			{
				_toldThem = true;
				MpLog.Info("the host has followers dressed by CultTweaker, but this copy cannot show them");
			}
			return;
		}
		Arm();
		int num = 0;
		for (int j = 0; j < b; j++)
		{
			if (TweakerLooks.Apply(array[j], (array2[j].Length == 0) ? null : array2[j]))
			{
				num++;
			}
		}
		if (num > 0)
		{
			MpLog.Info($"follower looks: {num} dressed the way {MpSession.PeerName} has them");
		}
	}
}
