using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using Lamb.UI;
using MMBiomeGeneration;
using MMTools;
using Map;
using UnityEngine;
using src.UINavigator;

namespace COTL_MP_Steam.Sync;

internal static class MapSync
{
	private const float ShowTimeoutSeconds = 5f;

	private const float StrandedSeconds = 1.5f;

	internal static bool Replaying;

	private static float _playableSince = -1f;
	private static uint? _hostMapEpoch;

	private static int _hostSeed;

	private static bool _haveHostSeed;

	private static bool _provisional;

	private static int _builtSeed;

	private static bool _haveBuilt;

	private static Point _lastVote;

	private static bool _hasVote;

	private static AdventureMapNode _votedNode;

	private const float ReshowNoticeSeconds = 2f;

	public static bool HasHostSeed => _haveHostSeed;

	public static float LastCancelAt { get; private set; } = -100f;

	public static float LastShownAt { get; private set; } = -100f;

	public static bool MapOpen
	{
		get
		{
			MapManager instance = MapManager.Instance;
			return OnScreen((instance != null) ? instance._adventureMapInstance : null);
		}
	}

	private static bool OnScreen(UIAdventureMapOverlayController overlay)
	{
		if ((UnityEngine.Object)(object)overlay != null && ((Component)(object)overlay).gameObject.activeInHierarchy)
		{
			return !overlay.IsHiding;
		}
		return false;
	}

	public static void HostCancelled()
	{
		LastCancelAt = Time.unscaledTime;
	}

	public static void HostMapHidden()
	{
		if (!MpSession.Connected)
		{
			return;
		}
		if (!MpSession.IsHost)
		{
			MpLog.Info("adventure map closed here; " + Caller());
			return;
		}
		float num = Time.unscaledTime - LastShownAt;
		MpLog.Info("adventure map closed here" + ((num < 2f) ? $", {num:0.00}s after it was shown" : "") + "; " + Caller());
		MpSession.Send(MsgId.MapShow, (NetWriter w) =>
		{
			w.WriteBool(value: false);
		}, reliable: true);
	}

	private static string Caller()
	{
		try
		{
			StackTrace stackTrace = new StackTrace(2, fNeedFileInfo: false);
			List<string> list = new List<string>();
			for (int i = 0; i < stackTrace.FrameCount; i++)
			{
				if (list.Count >= 8)
				{
					break;
				}
				MethodBase methodBase = stackTrace.GetFrame(i)?.GetMethod();
				if (!(methodBase == null))
				{
					string text = ((methodBase.DeclaringType != null) ? methodBase.DeclaringType.Name : "?");
					if (!text.StartsWith("MapSync") && !text.StartsWith("MapPatches"))
					{
						list.Add(text + "." + methodBase.Name);
					}
				}
			}
			return "via " + string.Join(" <- ", list.ToArray());
		}
		catch (Exception)
		{
			return "caller unknown";
		}
	}

	private static void OnMapShow(NetReader reader)
	{
		bool flag = reader.ReadBool();
		if (!MpSession.IsClient)
		{
			return;
		}
		_hostMapEpoch = flag ? MpSession.RoomEpoch : null;
		MapManager instance = MapManager.Instance;
		if (!(instance == null))
		{
			bool flag2 = OnScreen(instance._adventureMapInstance);
			if (flag && !flag2)
			{
				PlayerFarming.SetStateForAllPlayers(StateMachine.State.InActive);
				instance.ShowMap();
				MpLog.Info("the host opened the adventure map; opening ours");
			}
			else if (!flag)
			{
				CloseLocalMap("the host closed the adventure map; closing ours");
			}
		}
	}

	private static void EnterSilently(MapManager manager, Point point)
	{
		Node node = ((manager.CurrentMap != null) ? manager.CurrentMap.GetNode(point) : null);
		if (node == null)
		{
			MpLog.Warn($"the host's map node {point.x},{point.y} does not exist here; regenerating floor from host seed immediately");
			DungeonSync.TriggerPendingFloorRegenerateNow();
			return;
		}
		Replaying = true;
		try
		{
			manager.AddNodeToPath(node);
			manager.EnterNode(node);
			MpLog.Info($"took the host's map node {point.x},{point.y} without opening the map");
		}
		finally
		{
			Replaying = false;
		}
	}

	public static void ForceClose()
	{
		CloseLocalMap("closed the adventure map you were stuck on");
		HideLooseOverlay();
	}

	private static UIAdventureMapOverlayController FindLooseOverlay()
	{
		UIAdventureMapOverlayController[] array = UnityEngine.Object.FindObjectsOfType<UIAdventureMapOverlayController>();
		foreach (UIAdventureMapOverlayController uIAdventureMapOverlayController in array)
		{
			if ((UnityEngine.Object)(object)uIAdventureMapOverlayController != null && ((Component)(object)uIAdventureMapOverlayController).gameObject.activeInHierarchy)
			{
				return uIAdventureMapOverlayController;
			}
		}
		return null;
	}

	private static void HideLooseOverlay()
	{
		UIAdventureMapOverlayController[] array = UnityEngine.Object.FindObjectsOfType<UIAdventureMapOverlayController>();
		foreach (UIAdventureMapOverlayController uIAdventureMapOverlayController in array)
		{
			if (!((UnityEngine.Object)(object)uIAdventureMapOverlayController == null) && ((Component)(object)uIAdventureMapOverlayController).gameObject.activeInHierarchy)
			{
				try
				{
					uIAdventureMapOverlayController.Hide();
				}
				catch (Exception)
				{
				}
				((Component)(object)uIAdventureMapOverlayController).gameObject.SetActive(value: false);
				Diagnostics.Count("map-overlay-forced");
				MpLog.Info("an adventure map overlay was still in the scene; disabled it");
			}
		}
		UINavigatorNew instance = MonoSingleton<UINavigatorNew>.Instance;
		if (instance != null)
		{
			instance.LockInput = (instance.LockNavigation = false);
		}
		SimulationManager.UnPause();
		PlayerFarming.SetStateForAllPlayers();
	}

	public static void NodeEntered()
	{
		if (MpSession.Active && !(NetRunner.Instance == null))
		{
			NetRunner.Instance.StartCoroutine(HideAfterEntering());
		}
	}

	private static IEnumerator HideAfterEntering()
	{
		yield return new WaitForSecondsRealtime(2f);
		float deadline = Time.realtimeSinceStartup + 30f;
		while (Time.realtimeSinceStartup < deadline && MMTransition.IsPlaying)
		{
			yield return null;
		}
		yield return new WaitForSecondsRealtime(1.5f);
		if (MapOpen || !((UnityEngine.Object)(object)FindLooseOverlay() == null))
		{
			Diagnostics.Count("map-stranded-after-entry");
			CloseLocalMap("the map stayed up after entering the node; closing it");
			HideLooseOverlay();
		}
	}

	private static void WatchForStrandedOverlay()
	{
		if (!MpSession.IsClient || !MpSession.Connected || !MapOpen || _hostMapEpoch == MpSession.RoomEpoch)
		{
			_playableSince = -1f;
			return;
		}
		PlayerFarming local = Slots.Local;
		StateMachine.State state = ((local != null && local.state != null) ? local.state.CURRENT_STATE : StateMachine.State.InActive);
		if ((state != StateMachine.State.Idle && state != StateMachine.State.Moving && state != StateMachine.State.Dodging && state != StateMachine.State.Attacking) || MMTransition.IsPlaying)
		{
			_playableSince = -1f;
			return;
		}
		if (_playableSince < 0f)
		{
			_playableSince = Time.unscaledTime;
		}
		if (!(Time.unscaledTime - _playableSince < 1.5f))
		{
			_playableSince = -1f;
			Diagnostics.Count("map-stranded");
			CloseLocalMap("the adventure map was left over the game; closing it");
		}
	}

	private static void CloseLocalMap(string why)
	{
		MapManager instance = MapManager.Instance;
		if (OnScreen((instance != null) ? instance._adventureMapInstance : null))
		{
			instance.CloseMap();
			PlayerFarming.SetStateForAllPlayers();
			MpLog.Info(why);
		}
		SimulationManager.UnPause();
	}

	public static void Register()
	{
		MpSession.Register(MsgId.MapSeed, OnSeed);
		MpSession.Register(MsgId.MapNode, OnNode);
		MpSession.Register(MsgId.MapVote, OnVote);
		MpSession.Register(MsgId.MapShow, OnMapShow);
		MpSession.OnTick += WatchForStrandedOverlay;
		MpSession.OnStopped += () =>
		{
			_hostMapEpoch = null;
			_haveHostSeed = false;
			_provisional = false;
			_haveBuilt = false;
			_hasVote = false;
			_votedNode = null;
			_playableSince = -1f;
		};
	}

	public static void HostGenerated(MapManager manager)
	{
		if (MpSession.IsHost && MpSession.Connected && !(BiomeGenerator.Instance == null))
		{
			int seed = BiomeGenerator.Instance.Seed;
			int dlcNodeType = (DataManager.Instance != null) ? (int)DataManager.Instance.CurrentDLCNodeType : 0;
			int layer = GameManager.CurrentDungeonLayer;
			MpSession.Send(MsgId.MapSeed, (NetWriter w) =>
			{
				w.WriteInt(seed);
				w.WriteInt(dlcNodeType);
				w.WriteInt(layer);
			}, reliable: true);
			MpLog.Info($"sent the adventure map seed {seed}");
		}
	}

	public static bool GuestGenerate(MapManager manager, ref global::Map.Map result)
	{
		if (!MpSession.IsClient || !MpSession.Connected || manager == null || BiomeGenerator.Instance == null)
		{
			return true;
		}
		if (!_haveHostSeed)
		{
			_provisional = true;
			MpLog.Info("adventure map generated before the host's seed arrived; it will be rebuilt");
			return true;
		}
		_provisional = false;
		result = Build(manager, _hostSeed);
		return false;
	}

	private static global::Map.Map Build(MapManager manager, int seed)
	{
		BiomeGenerator.Instance.Seed = seed;
		global::Map.Map result = (manager.CurrentMap = MapGenerator.GetMap(manager.DungeonConfig));
		manager.MapGenerated = true;
		_builtSeed = seed;
		_haveBuilt = true;
		MpLog.Info($"adventure map built from the host's seed {seed}");
		return result;
	}

	private static void OnSeed(NetReader reader)
	{
		int num = reader.ReadInt();
		int dlcNodeType = (reader.Remaining >= 4) ? reader.ReadInt() : -1;
		int layer = (reader.Remaining >= 4) ? reader.ReadInt() : -1;
		if (!MpSession.IsClient)
		{
			return;
		}
		if (dlcNodeType >= 0 && DataManager.Instance != null)
		{
			DataManager.Instance.CurrentDLCNodeType = (DungeonWorldMapIcon.NodeType)dlcNodeType;
		}
		if (layer > 0)
		{
			GameManager.CurrentDungeonLayer = layer;
		}
		_hostSeed = num;
		_haveHostSeed = true;
		MapManager instance = MapManager.Instance;
		if (!(instance == null) && instance.MapGenerated && (_provisional || !_haveBuilt || _builtSeed != num))
		{
			string arg = (_provisional ? "our map was built before the host's seed arrived" : (MpSession.PeerName + " generated a new adventure map"));
			_provisional = false;
			bool flag = OnScreen(instance._adventureMapInstance);
			if (flag)
			{
				instance.CloseMap();
			}
			Build(instance, num);
			MpLog.Info($"{arg}; rebuilt ours from seed {num}");
			if (flag)
			{
				instance.ShowMap();
			}
		}
	}

	public static void HostChose(AdventureMapNode node)
	{
		if (MpSession.IsHost && MpSession.Connected && !Replaying && !(node == null) && node.MapNode != null)
		{
			Point point = node.MapNode.point;
			MpSession.Send(MsgId.MapNode, (NetWriter w) =>
			{
				w.WriteInt(point.x);
				w.WriteInt(point.y);
			}, reliable: true);
			MpLog.Info($"chose map node {point.x},{point.y}");
		}
	}

	private static void OnNode(NetReader reader)
	{
		_hostMapEpoch = null;
		int x = reader.ReadInt();
		int y = reader.ReadInt();
		if (MpSession.IsClient && !(NetRunner.Instance == null))
		{
			NetRunner.Instance.StartCoroutine(FollowNode(new Point(x, y)));
		}
	}

	private static IEnumerator FollowNode(Point point)
	{
		MapManager manager = MapManager.Instance;
		if (manager == null)
		{
			MpLog.Warn("the host chose a map node but there is no map here");
			yield break;
		}
		// Fast-fail if CurrentMap is already generated and definitely does not contain this node:
		// avoids a 5s map stall + 8s watchdog stall on floor transitions!
		if (manager.MapGenerated && manager.CurrentMap != null && manager.CurrentMap.GetNode(point) == null)
		{
			MpLog.Warn($"map node {point.x},{point.y} is not on this map; regenerating from host seed immediately");
			CloseLocalMap("closing map before immediate floor regenerate");
			DungeonSync.TriggerPendingFloorRegenerateNow();
			yield break;
		}
		UIAdventureMapOverlayController overlay = manager._adventureMapInstance;
		bool opened = false;
		if (!OnScreen(overlay))
		{
			if (!manager.MapGenerated || MMTransition.IsPlaying)
			{
				EnterSilently(manager, point);
				yield break;
			}
			overlay = manager.ShowMap(disableInput: true);
			opened = true;
		}
		float deadline = Time.realtimeSinceStartup + 5f;
		AdventureMapNode node = null;
		while (Time.realtimeSinceStartup < deadline)
		{
			if (OnScreen(overlay))
			{
				node = overlay.NodeFromPoint(point);
				if (node != null)
				{
					break;
				}
			}
			yield return null;
		}
		if (node == null)
		{
			MpLog.Warn($"map node {point.x},{point.y} is not on this map; the dungeon will follow the host's seed anyway");
			if (opened)
			{
				CloseLocalMap("closing the map we opened to look for the host's node");
			}
			EnterSilently(manager, point);
			yield break;
		}
		Replaying = true;
		try
		{
			overlay.OnNodeChosen(node);
		}
		finally
		{
			Replaying = false;
		}
		MpLog.Info($"following the host to map node {point.x},{point.y}");
	}

	public static void GuestHighlighted(AdventureMapNode node)
	{
		if (!MpSession.IsClient || !MpSession.Connected || Replaying || node == null || node.MapNode == null)
		{
			return;
		}
		Point point = node.MapNode.point;
		if (!_hasVote || !_lastVote.Equals(point))
		{
			_hasVote = true;
			_lastVote = point;
			MpSession.Send(MsgId.MapVote, (NetWriter w) =>
			{
				w.WriteInt(point.x);
				w.WriteInt(point.y);
			}, reliable: true);
		}
	}

	private static void OnVote(NetReader reader)
	{
		int x = reader.ReadInt();
		int y = reader.ReadInt();
		if (MpSession.IsHost)
		{
			_lastVote = new Point(x, y);
			_hasVote = true;
			ApplyVote();
		}
	}

	public static void HostMapShown()
	{
		if (!MpSession.Connected)
		{
			return;
		}
		if (!MpSession.IsHost)
		{
			MpLog.Info("adventure map opened here; " + Caller());
			return;
		}
		float unscaledTime = Time.unscaledTime;
		MpLog.Info("adventure map opened here" + ((unscaledTime - LastShownAt < 2f) ? $", {unscaledTime - LastShownAt:0.00}s after the last time" : "") + "; " + Caller());
		LastShownAt = unscaledTime;
		MpSession.Send(MsgId.MapShow, (NetWriter w) =>
		{
			w.WriteBool(value: true);
		}, reliable: true);
		if (_hasVote && !(NetRunner.Instance == null))
		{
			NetRunner.Instance.StartCoroutine(ApplyVoteWhenShown());
		}
	}

	private static IEnumerator ApplyVoteWhenShown()
	{
		float deadline = Time.realtimeSinceStartup + 5f;
		while (Time.realtimeSinceStartup < deadline)
		{
			UIAdventureMapOverlayController uIAdventureMapOverlayController = ((MapManager.Instance != null) ? MapManager.Instance._adventureMapInstance : null);
			if (OnScreen(uIAdventureMapOverlayController) && uIAdventureMapOverlayController.NodeFromPoint(_lastVote) != null)
			{
				break;
			}
			yield return null;
		}
		ApplyVote();
	}

	private static void ApplyVote()
	{
		UIAdventureMapOverlayController uIAdventureMapOverlayController = ((MapManager.Instance != null) ? MapManager.Instance._adventureMapInstance : null);
		if (!OnScreen(uIAdventureMapOverlayController))
		{
			return;
		}
		AdventureMapNode adventureMapNode = uIAdventureMapOverlayController.NodeFromPoint(_lastVote);
		if (adventureMapNode == null)
		{
			return;
		}
		if (_votedNode != null && _votedNode != adventureMapNode)
		{
			try
			{
				_votedNode.ShowNotification(show: false);
			}
			catch (Exception)
			{
			}
		}
		_votedNode = adventureMapNode;
		try
		{
			adventureMapNode.ShowNotification(show: true);
			adventureMapNode.Shake();
		}
		catch (Exception ex2)
		{
			MpLog.Warn("showing the guest's map vote: " + ex2.Message);
		}
		string text = ((adventureMapNode.NodeBlueprint != null) ? adventureMapNode.NodeBlueprint.nodeType.ToString() : $"{_lastVote.x},{_lastVote.y}");
		MpSession.Say(MpSession.PeerName + " votes for " + text);
	}
}
