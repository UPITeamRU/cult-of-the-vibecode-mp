using System.Collections;
using System.Collections.Generic;
using System.Text;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class SandboxSync
{
	private const float WaitSeconds = 30f;

	private static bool _havePending;

	private static int _pendingIndex;

	private static int _pendingType;

	private static int _pendingFleece;

	private static string _sentProgress;

	private static List<FollowerLocation> _hostBosses;

	public static void Register()
	{
		MpSession.Register(MsgId.DungeonScenario, OnScenario);
		MpSession.Register(MsgId.DungeonProgress, OnProgress);
		MpSession.OnTick += ShareProgress;
		MpSession.OnStopped += Forget;
	}

	private static void Forget()
	{
		_havePending = false;
		_sentProgress = null;
		_hostBosses = null;
	}

	private static void ShareProgress()
	{
		DungeonSandboxManager instance = DungeonSandboxManager.Instance;
		List<FollowerLocation> list = ((instance != null) ? instance.BossesCompleted : null);
		if (!MpSession.Connected || list == null)
		{
			_sentProgress = null;
			return;
		}
		if (!MpSession.IsHost)
		{
			if (_hostBosses != null && !(Signature(list) == Signature(_hostBosses)))
			{
				list.Clear();
				list.AddRange(_hostBosses);
			}
			return;
		}
		string text = Signature(list);
		if (text == _sentProgress)
		{
			return;
		}
		_sentProgress = text;
		FollowerLocation[] snapshot = list.ToArray();
		MpSession.Send(MsgId.DungeonProgress, (NetWriter w) =>
		{
			w.WriteUShort((ushort)snapshot.Length);
			FollowerLocation[] array = snapshot;
			foreach (FollowerLocation value in array)
			{
				w.WriteInt((int)value);
			}
		}, reliable: true);
		MpLog.Info($"purgatory progress: {snapshot.Length} boss(es) down; told {MpSession.PeerName}");
	}

	private static string Signature(List<FollowerLocation> bosses)
	{
		StringBuilder stringBuilder = new StringBuilder();
		foreach (FollowerLocation boss in bosses)
		{
			stringBuilder.Append((int)boss).Append(',');
		}
		return stringBuilder.ToString();
	}

	private static void OnProgress(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		List<FollowerLocation> list = new List<FollowerLocation>(num);
		for (int i = 0; i < num; i++)
		{
			list.Add((FollowerLocation)reader.ReadInt());
		}
		if (MpSession.IsClient)
		{
			_hostBosses = list;
			DungeonSandboxManager instance = DungeonSandboxManager.Instance;
			List<FollowerLocation> list2 = ((instance != null) ? instance.BossesCompleted : null);
			if (list2 != null && !(Signature(list2) == Signature(list)))
			{
				list2.Clear();
				list2.AddRange(list);
				MpLog.Info($"purgatory progress from {MpSession.PeerName}: {list.Count} boss(es) down, so the next island is theirs");
			}
		}
	}

	public static void HostLoaded(ScenarioData data)
	{
		if (MpSession.IsHost && MpSession.Connected && !(data == null))
		{
			int index = data.ScenarioIndex;
			int type = (int)data.ScenarioType;
			int fleece = DungeonSandboxManager.CurrentFleece;
			MpSession.Send(MsgId.DungeonScenario, (NetWriter w) =>
			{
				w.WriteInt(index);
				w.WriteInt(type);
				w.WriteInt(fleece);
			}, reliable: true);
			MpLog.Info($"entering purgatory with scenario {index} ({data.ScenarioType}), fleece {fleece}; told {MpSession.PeerName}");
		}
	}

	private static void OnScenario(NetReader reader)
	{
		int num = reader.ReadInt();
		int pendingType = reader.ReadInt();
		int pendingFleece = reader.ReadInt();
		if (MpSession.IsClient)
		{
			_pendingIndex = num;
			_pendingType = pendingType;
			_pendingFleece = pendingFleece;
			_havePending = true;
			MpLog.Info($"{MpSession.PeerName} chose purgatory scenario {num}; waiting for our sandbox scene");
		}
	}

	public static bool GuestLoadsTheHostsScenario(DungeonSandboxManager manager)
	{
		if (!MpSession.IsClient || !MpSession.Connected || manager == null)
		{
			return true;
		}
		manager.StartCoroutine(LoadWhenChosen(manager));
		return false;
	}

	private static IEnumerator LoadWhenChosen(DungeonSandboxManager manager)
	{
		float deadline = Time.realtimeSinceStartup + 30f;
		while (!_havePending && Time.realtimeSinceStartup < deadline)
		{
			yield return null;
		}
		if (!_havePending)
		{
			MpLog.Warn(MpSession.PeerName + "'s purgatory scenario never arrived; loading the first one so the screen is not left black");
			LoadFallback(manager);
			yield break;
		}
		ScenarioData scenarioData = Resolve(_pendingIndex, _pendingType);
		_havePending = false;
		_hostBosses = null;
		if (scenarioData == null)
		{
			MpLog.Warn($"purgatory scenario {_pendingIndex} does not exist here; loading the first one instead");
			LoadFallback(manager);
			yield break;
		}
		DungeonSandboxManager.CurrentFleece = _pendingFleece;
		DungeonSandboxManager.CurrentScenario = scenarioData;
		manager.LoadScenario(scenarioData);
		MpLog.Info($"loaded {MpSession.PeerName}'s purgatory scenario {_pendingIndex} ({scenarioData.ScenarioType})");
	}

	private static void LoadFallback(DungeonSandboxManager manager)
	{
		ScenarioData[] scenarioData = DungeonSandboxManager.ScenarioData;
		ScenarioData scenarioData2 = ((scenarioData != null && scenarioData.Length != 0) ? scenarioData[0] : null);
		if (scenarioData2 == null)
		{
			MMTransition.ResumePlay();
			MpLog.Warn("there are no purgatory scenarios here at all; resumed play on a bare sandbox scene");
		}
		else
		{
			DungeonSandboxManager.CurrentFleece = _pendingFleece;
			DungeonSandboxManager.CurrentScenario = scenarioData2;
			manager.LoadScenario(scenarioData2);
		}
	}

	private static ScenarioData Resolve(int index, int type)
	{
		ScenarioData[] scenarioData = DungeonSandboxManager.ScenarioData;
		if (scenarioData == null)
		{
			return null;
		}
		ScenarioData[] array = scenarioData;
		foreach (ScenarioData scenarioData2 in array)
		{
			if (scenarioData2 != null && scenarioData2.ScenarioIndex == index && scenarioData2.ScenarioType == (DungeonSandboxManager.ScenarioType)type)
			{
				return scenarioData2;
			}
		}
		array = scenarioData;
		foreach (ScenarioData scenarioData3 in array)
		{
			if (scenarioData3 != null && scenarioData3.ScenarioIndex == index)
			{
				return scenarioData3;
			}
		}
		return null;
	}
}
