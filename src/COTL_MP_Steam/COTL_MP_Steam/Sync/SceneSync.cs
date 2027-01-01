using System;
using System.Collections;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Patches;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.UI;
using Lamb.UI;
using MMBiomeGeneration;
using MMTools;
using Map;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class SceneSync
{
	internal const byte TriggerChangeLocation = 0;

	internal const byte TriggerBaseDungeonDoor = 1;

	internal const byte TriggerTempleBossDoor = 2;

	internal const byte TriggerNextLayerDoor = 3;

	internal const byte TriggerWorldMap = 4;

	internal const byte TriggerToShip = 5;

	internal const byte TriggerAdventureMapNode = 6;

	internal const byte TriggerGenericScene = 7;

	internal static bool Replaying;

	private static bool _newRunPending;

	private static FollowerLocation _newRunLocation;

	private static bool _inToShip;

	private static Action _pending;

	public static bool HasPending => _pending != null;

	private static float _nextGuestSceneReq;
	private static float _nextGuestScenePing;

	public static void Register()
	{
		MpSession.Register(MsgId.SceneChange, OnSceneChange);
		MpSession.Register(MsgId.SceneRequest, OnSceneRequest);
		MpSession.OnStopped += () =>
		{
			_newRunPending = false;
			_inToShip = false;
			_pending = null;
		};
	}

	public static void HostNewRun(FollowerLocation location)
	{
		if (MpSession.IsHost)
		{
			_newRunPending = true;
			_newRunLocation = location;
		}
	}

	public static void HostToShip(bool inside)
	{
		_inToShip = inside;
	}

	public static void HostPlayed(MMTransition.TransitionType type, string scene, float duration)
	{
		if (!MpSession.IsHost || string.IsNullOrEmpty(scene) || scene == MMTransition.NO_SCENE)
		{
			return;
		}
		if (scene == "Main Menu")
		{
			MpSession.Stop("the host returned to the main menu");
			return;
		}
		MpSession.SetJoinable(scene == "Base Biome 1");
		if (!MpSession.Connected)
		{
			_newRunPending = false;
			return;
		}
		uint roomEpoch = MpSession.AdvanceRoomEpoch();
		DungeonSync.ResetForScene(roomEpoch);
		byte kind = (byte)(_inToShip ? 2u : (_newRunPending ? 1u : 0u));
		int location = (int)_newRunLocation;
		_newRunPending = false;
		bool withSave = !SaveHandoff.Sending;
		int layer = GameManager.CurrentDungeonLayer;
		int previousLayer = GameManager.PreviousDungeonLayer;
		bool useAllLayers = GameManager.DungeonUseAllLayers;
		int floor = GameManager.CurrentDungeonFloor;
		int endless = GameManager.DungeonEndlessLevel;
		MpSession.Send(MsgId.SceneChange, (NetWriter w) =>
		{
			w.WriteByte(kind);
			w.WriteByte((byte)type);
			w.WriteString(scene);
			w.WriteFloat(duration);
			w.WriteInt(location);
			w.WriteInt(layer);
			w.WriteInt(previousLayer);
			w.WriteBool(useAllLayers);
			w.WriteInt(floor);
			w.WriteInt(endless);
			w.WriteBool(withSave);
			w.WriteUInt(roomEpoch);
		}, reliable: true, bulk: withSave); // Keep the scene instruction ahead of SaveEnd on the same ordered lane.
		MpLog.Info($"host is going to {scene} (kind {kind}, epoch {roomEpoch})");
		if (withSave)
		{
			SaveHandoff.BeginSend(scene, resync: true);
		}
	}

	public static void RunPending()
	{
		Action pending = _pending;
		_pending = null;
		pending?.Invoke();
	}

	/// <summary>
	/// Guest-initiated scene/crusade/boss-door/world-map/return-home/adventure-map request.
	/// triggerKind: 0=ChangeLocation, 1=BaseDungeonDoor, 2=TempleBossDoor, 3=NextLayerDoor,
	/// 4=WorldMap, 5=ToShip, 6=AdventureMapNode, 7=GenericScene
	/// </summary>
	public static void GuestRequestScene(byte triggerKind, string sceneOrName, int location, Vector3 triggerPos, bool pingOnly, bool ignoreMenus = false)
	{
		MenuPatches.PruneStaleMenus(clearForceBlock: false);
		if (!MpSession.IsClient || !MpSession.Connected || MMTransition.IsPlaying || (!ignoreMenus && UIMenuBase.ActiveMenus.Count > 0))
		{
			return;
		}
		float now = Time.unscaledTime;
		if (pingOnly)
		{
			if (now < _nextGuestScenePing)
			{
				return;
			}
			_nextGuestScenePing = now + 3f;
			MpSession.Say($"asked {MpSession.PeerName} to continue through the door");
		}
		else
		{
			if (now < _nextGuestSceneReq)
			{
				return;
			}
			_nextGuestSceneReq = now + 1.2f;
		}

		uint epoch = MpSession.RoomEpoch;
		MpSession.Send(MsgId.SceneRequest, (NetWriter w) =>
		{
			w.WriteUInt(epoch);
			w.WriteByte(triggerKind);
			w.WriteString(sceneOrName ?? "");
			w.WriteInt(location);
			w.WriteVector3(triggerPos);
			w.WriteBool(pingOnly);
		}, reliable: true);

		if (!pingOnly && (triggerKind == TriggerWorldMap || triggerKind == TriggerToShip) && NetRunner.Instance != null)
		{
			NetRunner.Instance.StartCoroutine(WatchGuestTravelFallback(epoch, fromPentagram: triggerKind == TriggerWorldMap));
		}
	}

	public static void GuestRequestGenericScene(string sceneName, int location, float duration, bool isNewRun, MMTransition.TransitionType transitionType)
	{
		MenuPatches.PruneStaleMenus(clearForceBlock: false);
		if (!MpSession.IsClient || !MpSession.Connected || MMTransition.IsPlaying || string.IsNullOrEmpty(sceneName))
		{
			return;
		}
		float now = Time.unscaledTime;
		if (now < _nextGuestSceneReq)
		{
			return;
		}
		_nextGuestSceneReq = now + 1.2f;

		uint epoch = MpSession.RoomEpoch;
		DataManager dm = DataManager.Instance;
		int dlcNodeType = (dm != null) ? (int)dm.CurrentDLCNodeType : 0;
		int dlcDungeonId = (dm != null) ? dm.CurrentDLCDungeonID : -1;
		int dungeonLayer = GameManager.CurrentDungeonLayer;
		int roomVariant = (dm != null) ? dm.RoomVariant : 0;
		byte extraFlags = 0;
		if (dm != null)
		{
			if (dm.DungeonBossFight) extraFlags |= 1;
			if (dm.IsMiniBoss) extraFlags |= 2;
			if (dm.IsLambGhostRescue) extraFlags |= 4;
		}
		if (GameManager.DungeonUseAllLayers) extraFlags |= 8;

		MpSession.Send(MsgId.SceneRequest, (NetWriter w) =>
		{
			w.WriteUInt(epoch);
			w.WriteByte(TriggerGenericScene);
			w.WriteString(sceneName);
			w.WriteInt(location);
			w.WriteVector3(new Vector3(duration, isNewRun ? 1f : 0f, (float)transitionType));
			w.WriteBool(value: false);
			// Optional trailing metadata (read only when reader.Remaining >= 17)
			w.WriteInt(dlcNodeType);
			w.WriteInt(dlcDungeonId);
			w.WriteInt(dungeonLayer);
			w.WriteInt(roomVariant);
			w.WriteByte(extraFlags);
		}, reliable: true);

		if (NetRunner.Instance != null)
		{
			NetRunner.Instance.StartCoroutine(WatchGuestTravelFallback(epoch, fromPentagram: false));
		}
	}

	private static IEnumerator WatchGuestTravelFallback(uint startEpoch, bool fromPentagram)
	{
		yield return new WaitForSecondsRealtime(2.5f);
		if (!MpSession.IsClient || !MpSession.Connected)
		{
			yield break;
		}
		if (MpSession.RoomEpoch != startEpoch || MMTransition.IsPlaying || SaveHandoff.Receiving || HasPending)
		{
			yield break;
		}
		// Host was likely busy (in a menu or ritual) and couldn't travel right now; make sure Guest isn't stuck hidden/InActive.
		if (fromPentagram && Interaction_BaseTeleporter.Instance != null)
		{
			Interaction_BaseTeleporter.Instance.TeleportIn();
		}
		else
		{
			PlayerFarming local = Slots.Local;
			if (local != null)
			{
				if (local.Spine != null)
				{
					MeshRenderer mr = local.Spine.GetComponent<MeshRenderer>();
					if (mr != null && !mr.enabled)
					{
						mr.enabled = true;
					}
					local.Spine.CustomMaterialOverride?.Clear();
				}
				if (local.state != null && local.state.CURRENT_STATE == StateMachine.State.InActive)
				{
					local.state.LockStateChanges = false;
					local.state.CURRENT_STATE = StateMachine.State.Idle;
				}
			}
			GameManager.GetInstance()?.OnConversationEnd();
		}
		Toasts.Show(Tone.Info, "!", MpSession.PeerName + " is busy; try travelling again");
	}

	private static void OnSceneRequest(NetReader reader)
	{
		uint clientEpoch = reader.ReadUInt();
		byte triggerKind = reader.ReadByte();
		string sceneOrName = reader.ReadString();
		FollowerLocation location = (FollowerLocation)reader.ReadInt();
		Vector3 triggerPos = reader.ReadVector3();
		bool pingOnly = reader.ReadBool();
		bool hasExtra = reader.Remaining >= 17;
		int dlcNodeType = hasExtra ? reader.ReadInt() : 0;
		int dlcDungeonId = hasExtra ? reader.ReadInt() : -1;
		int dungeonLayer = hasExtra ? reader.ReadInt() : 0;
		int roomVariant = hasExtra ? reader.ReadInt() : 0;
		byte extraFlags = hasExtra ? reader.ReadByte() : (byte)0;

		if (!MpSession.IsHost || !MpSession.Connected)
		{
			return;
		}
		MenuPatches.PruneStaleMenus(clearForceBlock: false);
		if (pingOnly || (Plugin.GuestCanTriggerDoors != null && !Plugin.GuestCanTriggerDoors.Value))
		{
			string label = !string.IsNullOrEmpty(sceneOrName) ? sceneOrName : location.ToString();
			Toasts.Show(Tone.Info, "!", $"{MpSession.PeerName} wants to go to {label}");
			return;
		}
		if (triggerKind == TriggerAdventureMapNode)
		{
			try
			{
				MapManager mm = MapManager.Instance;
				UIAdventureMapOverlayController overlay = (mm != null) ? mm._adventureMapInstance : null;
				if ((UnityEngine.Object)(object)overlay != null && ((Component)(object)overlay).gameObject.activeInHierarchy && !overlay.IsHiding)
				{
					Point pt = new Point(Mathf.RoundToInt(triggerPos.x), Mathf.RoundToInt(triggerPos.y));
					AdventureMapNode node = overlay.NodeFromPoint(pt);
					if (node != null && node.State == NodeStates.Attainable)
					{
						MpLog.Info($"{MpSession.PeerName} chose adventure map node {pt.x},{pt.y}; entering on host");
						overlay.OnNodeChosen(node);
					}
				}
			}
			catch (Exception ex)
			{
				MpLog.Warn($"handling Guest AdventureMap node choice: {ex.Message}");
			}
			return;
		}
		if (MMTransition.IsPlaying || UIMenuBase.ActiveMenus.Count > 0 || RitualSync.Active || ChoiceMenuSync.PeerChoosing)
		{
			string label = !string.IsNullOrEmpty(sceneOrName) ? sceneOrName : location.ToString();
			Toasts.Show(Tone.Info, "!", $"{MpSession.PeerName} wants to go to {label}");
			return;
		}
		_ = clientEpoch;

		try
		{
			switch (triggerKind)
			{
			case TriggerChangeLocation: // ChangeLocation
			{
				ChangeLocation best = null;
				float bestSq = float.MaxValue;
				foreach (ChangeLocation cl in UnityEngine.Object.FindObjectsOfType<ChangeLocation>())
				{
					if (cl == null || cl.Activated || !cl.isActiveAndEnabled) continue;
					if (!string.IsNullOrEmpty(sceneOrName) && cl.Scene != sceneOrName) continue;
					float dSq = (cl.transform.position - triggerPos).sqrMagnitude;
					if (dSq < bestSq)
					{
						bestSq = dSq;
						best = cl;
					}
				}
				if (best != null)
				{
					MpLog.Info($"{MpSession.PeerName} triggered ChangeLocation to {best.Scene}");
					SimulationManager.Pause();
					if (Slots.Local?.state != null)
					{
						Slots.Local.state.CURRENT_STATE = StateMachine.State.InActive;
					}
					best.Activated = true;
					MMTransition.Play(MMTransition.TransitionType.ChangeRoomWaitToResume, MMTransition.Effect.BlackFade, best.Scene, 1f, best.LocationName, SaveAndLoad.Save);
				}
				break;
			}
			case TriggerBaseDungeonDoor: // Interaction_BaseDungeonDoor
			{
				if ((!BaseGoopDoor.IsOpen || BaseGoopDoor.LockDoor) && PlayerFarming.Location == FollowerLocation.Base)
				{
					return;
				}
				Interaction_BaseDungeonDoor best = null;
				float bestSq = float.MaxValue;
				foreach (Interaction_BaseDungeonDoor d in UnityEngine.Object.FindObjectsOfType<Interaction_BaseDungeonDoor>())
				{
					if (d == null || d.Used || !d.Unlocked || !d.isActiveAndEnabled) continue;
					if (d.Location != location && d.SceneName != sceneOrName) continue;
					float dSq = (d.transform.position - triggerPos).sqrMagnitude;
					if (dSq < bestSq)
					{
						bestSq = dSq;
						best = d;
					}
				}
				if (best != null)
				{
					MpLog.Info($"{MpSession.PeerName} triggered crusade door to {best.SceneName} ({best.Location})");
					AudioManager.Instance?.StopCurrentMusic();
					AudioManager.Instance?.StopCurrentAtmos();
					PlayerFarming.ReloadAllFaith();
					best.Used = true;
					MMTransition.StopCurrentTransition();
					if (best.Location == FollowerLocation.Dungeon1_5 || best.Location == FollowerLocation.Dungeon1_6)
					{
						DataManager.Instance.CurrentDLCNodeType = DungeonWorldMapIcon.NodeType.Dungeon5_MiniBoss;
					}
					Interaction_BaseDungeonDoor.GetFloor(best.Location);
					MMTransition.Play(MMTransition.TransitionType.ChangeRoomWaitToResume, MMTransition.Effect.BlackFade, best.SceneName, 1f, "", SaveAndLoad.Save);
					GameManager.GetInstance()?.OnConversationNew();
				}
				break;
			}
			case TriggerTempleBossDoor: // Interaction_TempleBossDoor
			{
				Interaction_TempleBossDoor bossDoor = Interaction_TempleBossDoor.Instance;
				if (bossDoor != null && !bossDoor.Used && bossDoor.Unlocked)
				{
					MpLog.Info($"{MpSession.PeerName} triggered boss temple door");
					bossDoor.Used = true;
					MMTransition.StopCurrentTransition();
					MMTransition.Play(MMTransition.TransitionType.ChangeRoom, MMTransition.Effect.BlackFade, MMTransition.NO_SCENE, 0.5f, "", () =>
					{
						if (BiomeGenerator.Instance == null) return;
						if (BiomeGenerator.Instance.DungeonLocation == FollowerLocation.Boss_1 ||
							BiomeGenerator.Instance.DungeonLocation == FollowerLocation.Boss_2 ||
							BiomeGenerator.Instance.DungeonLocation == FollowerLocation.Boss_3 ||
							BiomeGenerator.Instance.DungeonLocation == FollowerLocation.Boss_4)
						{
							BiomeGenerator.ChangeRoom(0, 1);
						}
						else
						{
							BiomeGenerator.ChangeRoom(BiomeGenerator.BossCoords.x, BiomeGenerator.BossCoords.y);
						}
					});
				}
				break;
			}
			case TriggerNextLayerDoor: // NextLayer exit door -> open Adventure Map on Host
			{
				if (!RoomLockController.DoorsOpen || MapSync.MapOpen || MapManager.Instance == null)
				{
					return;
				}
				MpLog.Info($"{MpSession.PeerName} triggered NextLayer exit door; opening adventure map on host");
				MapManager.Instance.ShowMap();
				break;
			}
			case TriggerWorldMap: // World Map Pentagram travel
			{
				if (string.IsNullOrEmpty(sceneOrName) || sceneOrName == "Main Menu")
				{
					return;
				}
				MpLog.Info($"{MpSession.PeerName} chose World Map destination {sceneOrName} ({location})");
				DataManager dm = DataManager.Instance;
				if (dm != null)
				{
					dm.CurrentLocation = location;
					if (dm.VisitedLocations != null && !dm.VisitedLocations.Contains(location))
					{
						dm.VisitedLocations.Add(location);
					}
				}
				SimulationManager.Pause();
				MMTransition.StopCurrentTransition();
				MMTransition.Play(MMTransition.TransitionType.ChangeRoomWaitToResume, MMTransition.Effect.BlackFade, sceneOrName, 1f, "", SaveAndLoad.Save);
				break;
			}
			case TriggerToShip: // Return to Base (TeleportHome, Teleporter, DungeonPortal, Omnipresence)
			{
				string target = string.IsNullOrEmpty(sceneOrName) || sceneOrName == "Main Menu" ? "Base Biome 1" : sceneOrName;
				MpLog.Info($"{MpSession.PeerName} returned party to {target}");
				GameManager.ToShip(target, 1f);
				break;
			}
			case TriggerGenericScene: // Generic scene transition (DLC map, DoorRoomDoor, BaseChainDoor, HubBossDoor, NextBiome, etc.)
			{
				if (string.IsNullOrEmpty(sceneOrName) || sceneOrName == "Main Menu")
				{
					return;
				}
				float dur = Mathf.Clamp(triggerPos.x > 0.05f ? triggerPos.x : 1f, 0.5f, 1.5f);
				bool isNewRun = triggerPos.y > 0.5f;
				MMTransition.TransitionType tType = (MMTransition.TransitionType)Mathf.RoundToInt(triggerPos.z);
				if (tType == MMTransition.TransitionType.ChangeRoom)
				{
					tType = MMTransition.TransitionType.ChangeRoomWaitToResume;
				}
				MpLog.Info($"{MpSession.PeerName} triggered scene transition to {sceneOrName} ({location}, newRun={isNewRun})");
				if (hasExtra && DataManager.Instance != null)
				{
					DataManager dm = DataManager.Instance;
					dm.CurrentDLCNodeType = (DungeonWorldMapIcon.NodeType)dlcNodeType;
					if (dlcDungeonId >= 0)
					{
						dm.CurrentDLCDungeonID = dlcDungeonId;
					}
					dm.RoomVariant = roomVariant;
					dm.DungeonBossFight = (extraFlags & 1) != 0;
					dm.IsMiniBoss = (extraFlags & 2) != 0;
					dm.IsLambGhostRescue = (extraFlags & 4) != 0;
					GameManager.DungeonUseAllLayers = (extraFlags & 8) != 0;
					if (dungeonLayer > 0)
					{
						GameManager.NextDungeonLayer(dungeonLayer);
					}
				}
				if (isNewRun)
				{
					GameManager.NewRun("", InDungeon: false, location);
				}
				MMTransition.StopCurrentTransition();
				MMTransition.Play(tType, MMTransition.Effect.BlackFade, sceneOrName, dur, "", SaveAndLoad.Save);
				break;
			}
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn($"handling Guest SceneRequest kind {triggerKind}: {ex.Message}");
		}
	}

	private static void OnSceneChange(NetReader reader)
	{
		byte kind = reader.ReadByte();
		MMTransition.TransitionType type = (MMTransition.TransitionType)reader.ReadByte();
		string scene = reader.ReadString();
		float duration = reader.ReadFloat();
		int num = reader.ReadInt();
		FollowerLocation location = (FollowerLocation)ApiParity.FromWire("FollowerLocation", num);
		int layer = reader.ReadInt();
		int previousLayer = reader.ReadInt();
		bool useAllLayers = reader.ReadBool();
		int floor = reader.ReadInt();
		int endless = reader.ReadInt();
		bool flag = reader.ReadBool();
		uint roomEpoch = reader.Remaining >= 4 ? reader.ReadUInt() : MpSession.AdvanceRoomEpoch();
		if (MpSession.IsClient)
		{
			if (location != (FollowerLocation)num)
			{
				MpLog.Info($"run location {num} on the host is {(int)location} here");
			}
			MpSession.SetRoomEpoch(roomEpoch);
			DungeonSync.ResetForScene(roomEpoch);
			BaseRoomSync.ClearPending();
			HealthSync.ClearPartyWipe();
			if (flag)
			{
				MpLog.Info("host is going to " + scene + "; waiting for the refreshed save first");
				_pending = Follow;
			}
			else
			{
				Follow();
			}
		}
		void Follow()
		{
			MpLog.Info($"following the host to {scene} (epoch {roomEpoch})");
			MenuPatches.PruneStaleMenus(clearForceBlock: true);
			float followDuration = Mathf.Clamp(duration, 0.35f, 0.65f);
			Replaying = true;
			try
			{
				GameManager.CurrentDungeonLayer = layer;
				GameManager.PreviousDungeonLayer = previousLayer;
				GameManager.DungeonUseAllLayers = useAllLayers;
				GameManager.CurrentDungeonFloor = floor;
				GameManager.DungeonEndlessLevel = endless;
				MMTransition.StopCurrentTransition();
				switch (kind)
				{
				case 1:
					MMTransition.Play(type, MMTransition.Effect.BlackFade, scene, followDuration, "", () =>
					{
						SaveHandoff.ApplyPendingResync();
						GameManager.CurrentDungeonLayer = layer;
						GameManager.PreviousDungeonLayer = previousLayer;
						GameManager.DungeonUseAllLayers = useAllLayers;
						GameManager.CurrentDungeonFloor = floor;
						GameManager.DungeonEndlessLevel = endless;
						Replaying = true;
						try
						{
							GameManager.NewRun("", InDungeon: false, location);
						}
						finally
						{
							Replaying = false;
						}
						GameManager.CurrentDungeonLayer = layer;
						GameManager.PreviousDungeonLayer = previousLayer;
						GameManager.DungeonUseAllLayers = useAllLayers;
						GameManager.CurrentDungeonFloor = floor;
						GameManager.DungeonEndlessLevel = endless;
					});
					break;
				case 2:
					SimulationManager.Pause();
					PlayerFarming.CleanAllCharacters();
					MMTransition.Play(MMTransition.TransitionType.ChangeRoomWaitToResume, MMTransition.Effect.BlackFade, scene, followDuration, "", () =>
					{
						if (!SaveHandoff.ApplyPendingResync())
						{
							DataManager.ResetRunData();
						}
					});
					break;
				default:
					MMTransition.Play(type, MMTransition.Effect.BlackFade, scene, followDuration, "", () =>
					{
						SaveHandoff.ApplyPendingResync();
					});
					break;
				}
			}
			finally
			{
				Replaying = false;
			}
		}
	}
}
