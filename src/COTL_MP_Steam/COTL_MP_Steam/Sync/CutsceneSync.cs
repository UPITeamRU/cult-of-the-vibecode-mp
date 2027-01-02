using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using HarmonyLib;
using Lamb.UI;
using Lamb.UI.DeathScreen;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class CutsceneSync
{
	private const byte New = 0;

	private const byte Next = 1;

	private const byte End = 2;

	private const byte LetterBoxShow = 3;

	private const byte LetterBoxHide = 4;

	private const byte BossHudShow = 5;

	private const byte BossHudHide = 6;

	private const byte DeathScreen = 7;

	private const byte RespawnRoom = 8;

	private const byte RespawnDone = 9;

	private const byte PartyWipe = 10;

	private static int _pendingBossId;

	private static string _pendingBossName;

	private static float _pendingBossUntil;

	private static int _lastDeathScreenFrame = -1;

	private const byte TargetNone = 0;

	private const byte TargetEnemy = 1;

	private const byte TargetPlayer = 2;

	private const byte TargetPosition = 3;

	internal static bool Replaying;

	private const float SharedWindow = 45f;

	private const float SharedGrace = 5f;

	private static float _sharedUntil;

	private static GameObject _anchor;

	private static readonly string[] DriverNames = new string[38]
	{
		"Onboarding", "BiomeBaseManager", "BossIntro", "WolfBossIntro", "FinalBossIntroManager", "ExecutionerBossIntroRitual", "FrogBossIntroRitual", "JellyBossIntroRitual", "SpiderBossIntroRitual", "WormBossIntroRitual",
		"MidasBaseController", "MidasKilled", "Interaction_FollowerHappyNPC", "Interaction_FollowerSinNPC", "Interaction_SozoCrop", "Interaction_NightFox", "Interaction_DLCNightFox", "Interaction_CatLore", "Interaction_LoreHaro", "Interaction_DeathNPC",
		"Interaction_Fox", "Interaction_Plimbo", "NPC_Sozo", "NPC_SozoCave", "Interaction_GhostChildrenNPC", "Interaction_FlockadeNPC", "Interaction_BlacksmithNPC", "GhostNPC", "SummonGhostLambNPC", "Reveal_MysticShop",
		"MysticShopKeeperManager", "Interaction_BaalRescue", "Interaction_FireHealingRoomNPC", "NPC_TarotIntro", "RescueNPCGraveController", "RatauGiveSpells", "RatauGiveHealing", "SermonController"
	};

	private static Type[] _drivers;

	private static readonly Dictionary<Type, bool> _isDriver = new Dictionary<Type, bool>();

	private const float FrozenCheckSeconds = 2.5f;

	private static bool _pendingCutsceneEnd;

	private static bool _pendingEndSetIdle;

	private static bool _pendingEndShowHud;

	private static float _pendingEndAt;

	private static float _nextDriverCheckAt;

	private static float _letterboxStuckSince = -1f;

	private static float _lastCutsceneEndAt = -100f;

	internal static bool SharedOpen
	{
		get
		{
			if (MpSession.IsHost)
			{
				if (!(Time.unscaledTime < _sharedUntil))
				{
					return LocationManager.LocationIsDungeon(PlayerFarming.Location);
				}
				return true;
			}
			return false;
		}
	}

	internal static bool ReplayInteractions
	{
		get
		{
			if (MpSession.IsHost)
			{
				return LocationManager.LocationIsDungeon(PlayerFarming.Location);
			}
			return false;
		}
	}

	private static bool CanSend
	{
		get
		{
			if (MpSession.IsHost && MpSession.Connected && !Replaying && !InteractSync.Replaying)
			{
				return !ConversationSync.Replaying;
			}
			return false;
		}
	}

	private static Type[] Drivers()
	{
		if (_drivers != null)
		{
			return _drivers;
		}
		List<Type> list = new List<Type>(DriverNames.Length);
		List<string> list2 = new List<string>();
		string[] driverNames = DriverNames;
		foreach (string text in driverNames)
		{
			Type type = AccessTools.TypeByName(text);
			if (type != null)
			{
				list.Add(type);
			}
			else
			{
				list2.Add(text);
			}
		}
		if (list2.Count > 0)
		{
			MpLog.Info("these cutscene drivers are not in this game version: " + string.Join(", ", list2.ToArray()));
		}
		_drivers = list.ToArray();
		return _drivers;
	}

	private static bool DriverOnStack(out string reason)
	{
		reason = null;
		Type[] array = Drivers();
		if (array.Length == 0)
		{
			return false;
		}
		StackTrace stackTrace = new StackTrace(fNeedFileInfo: false);
		int frameCount = stackTrace.FrameCount;
		for (int i = 0; i < frameCount; i++)
		{
			StackFrame frame = stackTrace.GetFrame(i);
			Type type = ((frame != null && frame.GetMethod() != null) ? frame.GetMethod().DeclaringType : null);
			while (type != null)
			{
				if (!_isDriver.TryGetValue(type, out var value))
				{
					value = false;
					Type[] array2 = array;
					for (int j = 0; j < array2.Length; j++)
					{
						if (array2[j].IsAssignableFrom(type))
						{
							value = true;
							break;
						}
					}
					_isDriver[type] = value;
				}
				if (value)
				{
					reason = type.Name;
					return true;
				}
				type = type.DeclaringType;
			}
		}
		return false;
	}

	private static bool OpenIfDriverOnStack()
	{
		if (!MpSession.IsHost || !MpSession.Connected || SharedOpen)
		{
			return false;
		}
		if (Time.unscaledTime < _nextDriverCheckAt)
		{
			return false;
		}
		if (!DriverOnStack(out var reason))
		{
			_nextDriverCheckAt = Time.unscaledTime + 0.15f;
			return false;
		}
		OpenShared(reason);
		return true;
	}

	internal static void OpenShared(string reason)
	{
		if (MpSession.IsHost && MpSession.Connected)
		{
			bool flag = Time.unscaledTime < _sharedUntil;
			_sharedUntil = Time.unscaledTime + 45f;
			if (!flag)
			{
				MpLog.Info("sharing the " + reason + " cutscene with " + MpSession.PeerName);
			}
		}
	}

	private static void RefreshShared()
	{
		if (Time.unscaledTime < _sharedUntil)
		{
			_sharedUntil = Time.unscaledTime + 45f;
		}
	}

	public static void Register()
	{
		MpSession.Register(MsgId.Cutscene, OnCutscene);
		MpSession.OnStopped += WoolhavenSync.Reset;
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			DropAnchor();
			_pendingBossName = null;
			_sharedUntil = 0f;
			_pendingCutsceneEnd = false;
			_pendingEndSetIdle = false;
			_pendingEndShowHud = false;
			_pendingEndAt = 0f;
			_nextDriverCheckAt = 0f;
			_letterboxStuckSince = -1f;
			_lastCutsceneEndAt = -100f;
		};
	}

	private static void Tick()
	{
		if (MpSession.IsClient && _pendingCutsceneEnd)
		{
			bool timedOut = Time.unscaledTime - _pendingEndAt > 10f;
			if (!MMConversation.isPlaying || MMConversation.isBark || timedOut)
			{
				if (timedOut && MMConversation.isPlaying && !MMConversation.isBark && ConversationSync.Mirrored)
				{
					try
					{
						if (MMConversation.mmConversation != null)
						{
							MMConversation.mmConversation.CloseImmediately();
						}
						MMConversation.ClearConversation();
						ConversationSync.ResetLocalState();
					}
					catch (Exception ex)
					{
						MpLog.Warn("closing timed-out mirrored conversation: " + ex.Message);
					}
				}
				bool setIdle = _pendingEndSetIdle;
				bool showHud = _pendingEndShowHud;
				_pendingCutsceneEnd = false;
				ApplyCutsceneEnd(setIdle, showHud);
			}
		}
		// Safety net for stuck LetterBox / InActive with NO active dialogue, menu, ritual, or transition.
		if (MpSession.IsClient && MpSession.Connected)
		{
			PlayerFarming local = Slots.Local;
			bool stuckScreen = LetterBox.IsPlaying
				&& !MMConversation.isPlaying
				&& !MMTransition.IsPlaying
				&& !RitualSync.Active
				&& !WoolhavenSync.Presenting
				&& !FishingCatchSync.IsLocalFishing
				&& RoutineReplay.Active == null
				&& !ChoiceMenuSync.PeerChoosing
				&& UIMenuBase.ActiveMenus.Count == 0
				&& !FollowerCommandSync.HasActiveLocalInteraction
				&& (local == null || !local.GoToAndStopping);
			if (stuckScreen)
			{
				if (_letterboxStuckSince < 0f)
				{
					_letterboxStuckSince = Time.unscaledTime;
				}
				float threshold = (Time.unscaledTime - _lastCutsceneEndAt < 12f) ? 3.5f : 7f;
				if (Time.unscaledTime - _letterboxStuckSince >= threshold)
				{
					_letterboxStuckSince = -1f;
					LetterBox.Hide(ShowHUD: true);
					ApplyCutsceneEnd(setPlayerToIdle: true, showHUD: true);
					Diagnostics.Count("letterbox-autofree");
					MpLog.Info("cleared stuck LetterBox with no active conversation or ritual; restored control");
				}
			}
			else
			{
				_letterboxStuckSince = -1f;
			}
		}
		if (_pendingBossName != null && MpSession.IsClient)
		{
			UnitObject unit;
			if (Time.unscaledTime > _pendingBossUntil)
			{
				MpLog.Info("boss '" + _pendingBossName + "' never appeared here; no boss bar");
				_pendingBossName = null;
			}
			else if (EnemySync.TryGetUnit(_pendingBossId, out unit) && !(unit.health == null))
			{
				UIBossHUD.Play(unit.health, _pendingBossName);
				PuppetHealthChanged(unit);
				_pendingBossName = null;
			}
		}
	}

	/// <summary>
	/// BUG-15: True when conversation-driven cutscene mirroring (New/Next/End/LetterBox) is active.
	/// When Host turned off Feature.Conversations, skip sending conversation-driven cutscene camera/letterbox
	/// transitions while still sending critical non-conversation cutscenes (boss HUD, death screen,
	/// party wipe, respawn room).
	/// </summary>
	private static bool ConversationCutsceneSyncEnabled => Features.On(Feature.Conversations);

	public static void HostDeathScreen(UIDeathScreenOverlayController.Results result)
	{
		if (CanSend && _lastDeathScreenFrame != Time.frameCount)
		{
			_lastDeathScreenFrame = Time.frameCount;
			MpSession.Send(MsgId.Cutscene, (NetWriter w) =>
			{
				w.WriteByte(7);
				w.WriteInt((int)result);
			}, reliable: true);
		}
	}

	public static void HostPartyWipe(PlayerFarming died)
	{
		if (!CanSend || died == null)
		{
			return;
		}
		int slot = PlayerFarming.players.IndexOf(died);
		if (slot >= 0)
		{
			MpSession.Send(MsgId.Cutscene, (NetWriter w) =>
			{
				w.WriteByte(10);
				w.WriteByte((byte)slot);
			}, reliable: true);
			MpLog.Info("both players are down; the run is over for " + MpSession.PeerName + " too");
		}
	}

	public static void HostRespawnRoom()
	{
		if (CanSend)
		{
			MpSession.Send(MsgId.Cutscene, (NetWriter w) =>
			{
				w.WriteByte(8);
			}, reliable: true);
			MpLog.Info("entering the respawn room; bringing " + MpSession.PeerName + " along");
		}
	}

	public static void HostRespawnDone()
	{
		if (CanSend)
		{
			MpSession.Send(MsgId.Cutscene, (NetWriter w) =>
			{
				w.WriteByte(9);
			}, reliable: true);
			MpLog.Info("leaving the respawn room; " + MpSession.PeerName + " follows");
		}
	}

	public static void HostNew(bool setPlayerInactive, bool snapLetterBox, bool showLetterBox)
	{
		if (!CanSend || !ConversationCutsceneSyncEnabled || ConversationSync.InPlayCall)
		{
			return;
		}
		OpenIfDriverOnStack();
		if (SharedOpen)
		{
			RefreshShared();
			MpSession.Send(MsgId.Cutscene, (NetWriter w) =>
			{
				w.WriteByte(0);
				w.WriteBool(setPlayerInactive);
				w.WriteBool(snapLetterBox);
				w.WriteBool(showLetterBox);
			}, reliable: true);
		}
	}

	public static void HostNext(GameObject speaker, float zoom)
	{
		if (!CanSend || !ConversationCutsceneSyncEnabled || ConversationSync.InPlayCall)
		{
			return;
		}
		if (!MMConversation.isPlaying && OpenIfDriverOnStack() && LetterBox.IsPlaying)
		{
			MpSession.Send(MsgId.Cutscene, (NetWriter w) =>
			{
				w.WriteByte(0);
				w.WriteBool(value: false);
				w.WriteBool(value: false);
				w.WriteBool(value: true);
			}, reliable: true);
		}
		if (!SharedOpen)
		{
			return;
		}
		RefreshShared();
		byte kind = 0;
		int id = 0;
		Vector3 position = Vector3.zero;
		if (speaker != null)
		{
			PlayerFarming componentInParent = speaker.GetComponentInParent<PlayerFarming>();
			if (componentInParent != null)
			{
				kind = 2;
				id = PlayerFarming.players.IndexOf(componentInParent);
			}
			else if (EnemySync.TryGetId(speaker, out id) || (speaker.GetComponentInParent<UnitObject>() != null && EnemySync.TryGetId(speaker.GetComponentInParent<UnitObject>().gameObject, out id)))
			{
				kind = 1;
			}
			else
			{
				kind = 3;
				position = speaker.transform.position;
			}
		}
		MpSession.Send(MsgId.Cutscene, (NetWriter w) =>
		{
			w.WriteByte(1);
			w.WriteByte(kind);
			w.WriteInt(id);
			w.WriteVector3(position);
			w.WriteFloat(zoom);
		}, reliable: true);
	}

	public static void HostEnd(bool setPlayerToIdle, bool showHud)
	{
		WoolhavenSync.HostEnd();
		if (CanSend && ConversationCutsceneSyncEnabled && SharedOpen)
		{
			_sharedUntil = Mathf.Min(_sharedUntil, Time.unscaledTime + 5f);
			MpSession.Send(MsgId.Cutscene, (NetWriter w) =>
			{
				w.WriteByte(2);
				w.WriteBool(setPlayerToIdle);
				w.WriteBool(showHud);
			}, reliable: true);
		}
	}

	public static void HostLetterBox(bool show, bool flag)
	{
		if (!CanSend || !ConversationCutsceneSyncEnabled || ConversationSync.InPlayCall)
		{
			return;
		}
		if (show)
		{
			OpenIfDriverOnStack();
		}
		if (SharedOpen)
		{
			if (show)
			{
				RefreshShared();
			}
			MpSession.Send(MsgId.Cutscene, (NetWriter w) =>
			{
				w.WriteByte((byte)(show ? 3 : 4));
				w.WriteBool(flag);
			}, reliable: true);
		}
	}

	public static void HostBossHud(Health boss, string name)
	{
		if (CanSend && !(boss == null) && EnemySync.TryGetId(boss.gameObject, out var id))
		{
			MpSession.Send(MsgId.Cutscene, (NetWriter w) =>
			{
				w.WriteByte(5);
				w.WriteInt(id);
				w.WriteString(name ?? "");
			}, reliable: true);
		}
	}

	public static void HostBossHudHidden()
	{
		if (CanSend)
		{
			MpSession.Send(MsgId.Cutscene, (NetWriter w) =>
			{
				w.WriteByte(6);
			}, reliable: true);
		}
	}

	public static void PuppetHealthChanged(UnitObject unit)
	{
		UIBossHUD instance = UIBossHUD.Instance;
		if (!(instance == null) && !(unit == null) && !(unit.health == null) && !(instance.boss != unit.health) && !(unit.health.totalHP <= 0f))
		{
			instance.ForceHealthAmount(Mathf.Clamp01(unit.health.HP / unit.health.totalHP), 0.25f);
		}
	}

	private static void WatchForStillFrozen()
	{
		if (NetRunner.Instance != null)
		{
			NetRunner.Instance.StartCoroutine(StillFrozenCheck());
		}
	}

	private static IEnumerator StillFrozenCheck()
	{
		yield return new WaitForSecondsRealtime(FrozenCheckSeconds);
		PlayerFarming local = Slots.Local;
		if (local == null || local.state == null)
		{
			yield break;
		}
		if (MMConversation.isPlaying && !MMConversation.isBark)
		{
			yield break;
		}
		if (LetterBox.IsPlaying || MMTransition.IsPlaying || UIMenuBase.ActiveMenus.Count > 0 || RitualSync.Active || ChoiceMenuSync.PeerChoosing || FishingCatchSync.IsLocalFishing || local.GoToAndStopping)
		{
			yield break;
		}
		if (local.state.CURRENT_STATE == StateMachine.State.InActive)
		{
			// BUG-07: Automatically unfreeze Guest instead of leaving them softlocked InActive!
			local.state.LockStateChanges = false;
			local.state.CURRENT_STATE = StateMachine.State.Idle;
			PlayerFarming.SetCollidersActive(collidersActive: true);
			HUD_Manager.Instance?.Show(0);
			DropAnchor();
			GameManager gm = GameManager.GetInstance();
			if (gm != null)
			{
				gm.CameraResetTargetZoom();
				gm.AddPlayerToCamera();
			}
			Diagnostics.Count("cutscene-autofree");
			MpLog.Info($"still InActive {FrozenCheckSeconds:0.#}s after {MpSession.PeerName}'s cutscene ended; automatically restored player control and HUD");
		}
	}

	private static void ApplyCutsceneEnd(bool setPlayerToIdle, bool showHUD)
	{
		GameManager instance = GameManager.GetInstance();
		if (instance == null)
		{
			return;
		}
		Replaying = true;
		try
		{
			instance.OnConversationEnd(setPlayerToIdle, showHUD);
			if (setPlayerToIdle)
			{
				PlayerFarming local = Slots.Local;
				if (local != null && local.state != null && local.state.CURRENT_STATE == StateMachine.State.InActive && UIMenuBase.ActiveMenus.Count == 0 && !MMTransition.IsPlaying)
				{
					local.state.LockStateChanges = false;
					local.state.CURRENT_STATE = StateMachine.State.Idle;
				}
			}
			DropAnchor();
		}
		catch (Exception ex)
		{
			MpLog.Warn("finishing a cutscene step: " + ex.Message);
		}
		finally
		{
			Replaying = false;
		}
		WatchForStillFrozen();
	}

	private static void OnCutscene(NetReader reader)
	{
		byte b = reader.ReadByte();
		if (!MpSession.IsClient)
		{
			return;
		}
		GameManager instance = GameManager.GetInstance();
		Replaying = true;
		try
		{
			switch (b)
			{
			case WoolhavenSync.CutsceneOp:
				WoolhavenSync.Receive(reader);
				break;
			case 0:
			{
				reader.ReadBool();
				bool snapLetterBox = reader.ReadBool();
				bool showLetterBox = reader.ReadBool();
				if (ConversationCutsceneSyncEnabled && !MMConversation.isPlaying && !(instance == null))
				{
					_pendingCutsceneEnd = false;
					instance.OnConversationNew(SetPlayerInactive: false, snapLetterBox, showLetterBox, Slots.Local);
				}
				break;
			}
			case 1:
			{
				byte kind = reader.ReadByte();
				int id = reader.ReadInt();
				Vector3 position = reader.ReadVector3();
				float zoom = reader.ReadFloat();
				if (ConversationCutsceneSyncEnabled && !MMConversation.isPlaying && !(instance == null))
				{
					instance.OnConversationNext(Resolve(kind, id, position), zoom);
				}
				break;
			}
			case 2:
			{
				// BUG-07: Honor Host's setPlayerToIdle bool and queue instead of dropping when conversation is open!
				bool setPlayerToIdle = reader.ReadBool();
				bool showHUD = reader.ReadBool();
				if (!ConversationCutsceneSyncEnabled || FishingCatchSync.IsLocalFishing)
				{
					break;
				}
				_lastCutsceneEndAt = Time.unscaledTime;
				if (MMConversation.isPlaying && !MMConversation.isBark)
				{
					_pendingCutsceneEnd = true;
					_pendingEndSetIdle = setPlayerToIdle;
					_pendingEndShowHud = showHUD;
					_pendingEndAt = Time.unscaledTime;
					MpLog.Info("queued " + MpSession.PeerName + "'s cutscene end until local conversation closes");
					WatchForStillFrozen();
				}
				else if (instance != null)
				{
					_pendingCutsceneEnd = false;
					Replaying = false;
					ApplyCutsceneEnd(setPlayerToIdle, showHUD);
				}
				break;
			}
			case 3:
			{
				bool snap = reader.ReadBool();
				if (ConversationCutsceneSyncEnabled)
				{
					LetterBox.Show(snap);
				}
				break;
			}
			case 4:
			{
				bool showHud = reader.ReadBool();
				if (ConversationCutsceneSyncEnabled && !FishingCatchSync.IsLocalFishing)
				{
					LetterBox.Hide(showHud);
				}
				break;
			}
			case 5:
			{
				int pendingBossId = reader.ReadInt();
				string pendingBossName = reader.ReadString();
				_pendingBossId = pendingBossId;
				_pendingBossName = pendingBossName;
				_pendingBossUntil = Time.unscaledTime + 15f;
				break;
			}
			case 6:
				_pendingBossName = null;
				if (UIBossHUD.Instance != null)
				{
					UIBossHUD.Hide();
				}
				break;
			case 7:
			{
				UIDeathScreenOverlayController.Results result = (UIDeathScreenOverlayController.Results)reader.ReadInt();
				UIManager instance3 = MonoSingleton<UIManager>.Instance;
				if (instance3 != null)
				{
					instance3.ShowDeathScreenOverlay(result);
				}
				break;
			}
			case 10:
				HealthSync.GuestPartyWipe(reader.ReadByte());
				break;
			case 8:
				if (RespawnRoomManager.Instance == null)
				{
					MpLog.Warn("the host entered the respawn room but this scene has none");
					break;
				}
				MpLog.Info("the host entered the respawn room; following");
				RespawnRoomManager.Play();
				break;
			case 9:
			{
				RespawnRoomManager instance2 = RespawnRoomManager.Instance;
				if (instance2 == null || !instance2.gameObject.activeSelf)
				{
					MpLog.Info("the host left the respawn room; ours was not open");
					break;
				}
				MpLog.Info("the host left the respawn room; following");
				instance2.PlayRespawn();
				break;
			}
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("replaying a cutscene step: " + ex.Message);
		}
		finally
		{
			Replaying = false;
		}
	}

	private static GameObject Resolve(byte kind, int id, Vector3 position)
	{
		switch (kind)
		{
		case 2:
			if (!(Slots.Local != null))
			{
				return null;
			}
			return Slots.Local.gameObject;
		case 1:
		{
			if (!EnemySync.TryGetUnit(id, out var unit))
			{
				return null;
			}
			return unit.gameObject;
		}
		case 3:
			if (_anchor == null)
			{
				_anchor = new GameObject("MP Cutscene Anchor");
			}
			_anchor.transform.position = position;
			return _anchor;
		default:
			return null;
		}
	}

	private static void DropAnchor()
	{
		if (!(_anchor == null))
		{
			UnityEngine.Object.Destroy(_anchor);
			_anchor = null;
		}
	}
}
