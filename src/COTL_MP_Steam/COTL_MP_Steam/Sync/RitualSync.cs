using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using DG.Tweening;
using HarmonyLib;
using Lamb.UI;
using Lamb.UI.FollowerSelect;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class RitualSync
{
	internal static bool Replaying;

	internal static bool ReplayActive;

	internal static bool InAltarWalk;

	private const int SermonWireMarker = -100;

	private const int Choice1Code = -10;

	private const int Choice2Code = -11;

	private static bool _localActive;

	private static PlayerFarming _actor;

	private static readonly FieldInfo CurrentRitualField = AccessTools.Field(typeof(Interaction_TempleAltar), "CurrentRitual");

	private static readonly FieldInfo InitialInteractionField = AccessTools.Field(typeof(Interaction_TempleAltar), "initialInteraction");

	private static PlayerFarming _previousInstance;

	private static UIFollowerSelectMenuController _pendingMenu;

	private static ChoiceIndicator _pendingChoiceIndicator;

	private static Action _pendingChoice1;

	private static Action _pendingChoice2;

	private static readonly Queue<int> PendingTargets = new Queue<int>();

	private static readonly Queue<int> PendingChoices = new Queue<int>();

	private static readonly HashSet<UpgradeSystem.Type> LocalOnly = new HashSet<UpgradeSystem.Type>
	{
		UpgradeSystem.Type.Ritual_UnlockCurse,
		UpgradeSystem.Type.Ritual_UnlockWeapon
	};

	private static UpgradeSystem.Type _lastSentType;

	private static int _lastSentFrame = -10;

	private static int _pendingSeed;

	private static bool _hasPendingSeed;

	private static UpgradeSystem.Type _lastReplayType;

	private static int _lastReplayFrame = -10;

	private static int _replaySeq;

	private static bool _needsPostReplayCleanup;

	private static readonly List<int> Audience = new List<int>();

	private static bool _useAudience;

	private static bool _loggedEmptyAudience;

	private const float AltarReach = 1.5f;

	private static float _nextAltarNotice;

	private static float _replayEndedAt = -100f;

	public static bool Active
	{
		get
		{
			if (!_localActive)
			{
				return ReplayActive;
			}
			return true;
		}
	}

	public static bool LocalActive => _localActive;

	private static string TypeName => typeof(UpgradeSystem.Type).Name;

	public static bool SinglePlayerAltarWalk(Interaction_TempleAltar altar, Action callback, ref IEnumerator result)
	{
		if (!MpSession.Connected || altar == null)
		{
			return false;
		}
		result = SinglePlayerAltarWalkRoutine(altar, callback);
		return true;
	}

	private static IEnumerator SinglePlayerAltarWalkRoutine(Interaction_TempleAltar altar, Action callback)
	{
		PlayerFarming walker = altar.playerFarming ?? Slots.Local;
		ChurchFollowerManager church = ChurchFollowerManager.Instance;
		if (walker != null && church != null && church.AltarPosition != null)
		{
			InAltarWalk = true;
			try
			{
				walker.GoToAndStop(church.AltarPosition.position, altar.gameObject, IdleOnEnd: false, DisableCollider: false, () =>
				{
					if (walker != null && ChurchFollowerManager.Instance != null && ChurchFollowerManager.Instance.AltarPosition != null)
					{
						walker.transform.DOMove(ChurchFollowerManager.Instance.AltarPosition.transform.position, 0.1f).SetEase(Ease.InOutSine).SetUpdate(isIndependentUpdate: true);
					}
				}, 5f, forcePositionOnTimeout: true, null, groupAction: false, groupAbortCurrentGoto: false, groupLeader: true, forceAstar: true);
			}
			finally
			{
				InAltarWalk = false;
			}
			yield return new WaitForEndOfFrame();
			float until = Time.unscaledTime + 5.5f;
			while (walker != null && walker.GoToAndStopping && Time.unscaledTime < until)
			{
				yield return null;
			}
			if (walker != null && walker.GoToAndStopping)
			{
				walker.AbortGoTo();
				if (ChurchFollowerManager.Instance != null && ChurchFollowerManager.Instance.AltarPosition != null)
				{
					walker.transform.position = ChurchFollowerManager.Instance.AltarPosition.position;
				}
			}
		}
		callback?.Invoke();
	}

	public static bool GuestSermonRefused(Interaction_TempleAltar altar)
	{
		if (!MpSession.IsClient || !MpSession.Connected || altar == null)
		{
			return false;
		}
		InteractSync.NotifyHostOfTierB("Temple Sermon", altar.transform.position);
		MpLog.Info("notified host that guest wants to start a sermon");
		try
		{
			CleanCancelAltar(altar);
		}
		catch (Exception ex)
		{
			MpLog.Warn("closing the altar after a sermon ping: " + ex.Message);
		}
		return true;
	}

	private static void CleanCancelAltar(Interaction_TempleAltar altar)
	{
		UIManager ui = MonoSingleton<UIManager>.Instance;
		if (ui != null)
		{
			ui.ForceBlockMenus = false;
			ui.ForceDisableSaving = false;
			ui.ForceBlockPause = false;
		}
		if (PlayerFarming.Instance?.PlayerDoctrineStone?.Spine != null)
		{
			PlayerFarming.Instance.PlayerDoctrineStone.Spine.unscaledTime = false;
		}
		SimulationManager.UnPause();
		Time.timeScale = 1f;
		if (PlayerFarming.players != null)
		{
			foreach (PlayerFarming p in PlayerFarming.players)
			{
				if (p == null)
				{
					continue;
				}
				if (p.Spine != null)
				{
					p.Spine.UseDeltaTime = true;
				}
				if (p.state != null)
				{
					p.state.LockStateChanges = false;
					if (!Slots.IsRemote(p) && (p.state.CURRENT_STATE == StateMachine.State.CustomAnimation || p.state.CURRENT_STATE == StateMachine.State.InActive))
					{
						p.state.CURRENT_STATE = StateMachine.State.Idle;
					}
				}
			}
		}
		GameManager gm = GameManager.GetInstance();
		if (gm != null)
		{
			gm.CameraSetOffset(Vector3.zero);
			if (gm.CamFollowTarget != null)
			{
				gm.CamFollowTarget.DisablePlayerLook = false;
			}
			gm.OnConversationEnd();
		}
		if (CultFaithManager.Instance?.BarController != null)
		{
			CultFaithManager.Instance.BarController.UseQueuing = false;
		}
		if (altar != null)
		{
			InitialInteractionField?.SetValue(altar, true);
			altar.ResetSprite();
			altar.Activated = false;
			altar.Interacted = false;
			altar.HasChanged = true;
			if (altar.state != null && !Slots.IsRemote(altar.playerFarming))
			{
				altar.state.CURRENT_STATE = StateMachine.State.Idle;
			}
		}
	}

	public static void LocalSermonStarted(SermonController controller, StateMachine state)
	{
		if (Replaying || InteractSync.Replaying || !MpSession.Connected || controller == null || state == null)
		{
			return;
		}
		PlayerFarming actor = state.GetComponent<PlayerFarming>();
		if (Slots.IsRemote(actor))
		{
			return;
		}
		if (_localActive && Time.frameCount - _lastSentFrame <= 1)
		{
			return;
		}
		int seed = Environment.TickCount ^ (Time.frameCount * 397) ^ 0x5E20;
		UnityEngine.Random.InitState(seed);
		_localActive = true;
		Checkpoints.OwnerStarted();
		_lastSentFrame = Time.frameCount;
		List<int> audience = new List<int>();
		if (Ritual.FollowerToAttendSermon != null)
		{
			foreach (FollowerBrain item in Ritual.FollowerToAttendSermon)
			{
				if (item?.Info != null)
				{
					audience.Add(item.Info.ID);
				}
			}
		}
		MpSession.Send(MsgId.RitualStart, (NetWriter w) =>
		{
			w.WriteInt(SermonWireMarker);
			w.WriteInt(seed);
			w.WriteUShort((ushort)audience.Count);
			foreach (int item2 in audience)
			{
				w.WriteInt(item2);
			}
		}, reliable: true);
		MpLog.Info($"Sermon started with {audience.Count} attending (seed {seed}); told {MpSession.PeerName}");
	}

	public static void Register()
	{
		MpSession.Register(MsgId.RitualStart, OnStart);
		MpSession.Register(MsgId.RitualTarget, OnTarget);
		MpSession.Register(MsgId.RitualCancel, OnCancel);
		MpSession.Register(MsgId.RitualFinished, OnRitualFinished);
		Ritual.OnEnd = (Action<bool>)Delegate.Combine(Ritual.OnEnd, new Action<bool>(OnRitualEnd));
		SermonController.OnEnd = (Action<bool>)Delegate.Combine(SermonController.OnEnd, new Action<bool>(OnRitualEnd));
		MpSession.OnStopped += () =>
		{
			_localActive = false;
			_hasPendingSeed = false;
			bool needClean = ReplayActive || _needsPostReplayCleanup;
			Restore();
			if (needClean)
			{
				CleanupReplayedRitual();
			}
		};
	}

	public static void BeforeLocalPerformed(Interaction_TempleAltar altar, UpgradeSystem.Type type)
	{
		_hasPendingSeed = false;
		if (Replaying || InteractSync.Replaying || !MpSession.Connected || altar == null || Slots.IsRemote(altar.playerFarming) || LocalOnly.Contains(type))
		{
			return;
		}
		_pendingSeed = Environment.TickCount ^ (Time.frameCount * 397) ^ ((int)type * 17);
		_hasPendingSeed = true;
		UnityEngine.Random.InitState(_pendingSeed);
	}

	public static void LocalPerformed(Interaction_TempleAltar altar, UpgradeSystem.Type type)
	{
		if (Replaying || InteractSync.Replaying || !MpSession.Connected || altar == null || Slots.IsRemote(altar.playerFarming))
		{
			_hasPendingSeed = false;
			return;
		}
		if (LocalOnly.Contains(type))
		{
			_hasPendingSeed = false;
			MpLog.Info($"{type} stays local; it opens a picker");
			return;
		}
		if (_localActive && _lastSentType == type && Time.frameCount - _lastSentFrame <= 1)
		{
			_hasPendingSeed = false;
			MpLog.Info($"{type} started twice in one frame; told {MpSession.PeerName} once");
			return;
		}
		int seed = _hasPendingSeed ? _pendingSeed : (Environment.TickCount ^ (Time.frameCount * 397));
		_hasPendingSeed = false;
		_localActive = true;
		Checkpoints.OwnerStarted();
		_lastSentType = type;
		_lastSentFrame = Time.frameCount;
		int wire = ApiParity.ToWire(TypeName, (int)type);
		List<int> audience = new List<int>();
		if (Ritual.FollowerToAttendSermon != null)
		{
			foreach (FollowerBrain item in Ritual.FollowerToAttendSermon)
			{
				if (item?.Info != null)
				{
					audience.Add(item.Info.ID);
				}
			}
		}
		MpSession.Send(MsgId.RitualStart, (NetWriter w) =>
		{
			w.WriteInt(wire);
			w.WriteInt(seed);
			w.WriteUShort((ushort)audience.Count);
			foreach (int item2 in audience)
			{
				w.WriteInt(item2);
			}
		}, reliable: true);
		MpLog.Info($"{type} started with {audience.Count} attending (seed {seed}); told {MpSession.PeerName}");
	}

	public static bool UseRelayedAudience(ref List<FollowerBrain> result)
	{
		if (!_useAudience)
		{
			return false;
		}
		List<FollowerBrain> list = new List<FollowerBrain>();
		foreach (int item in Audience)
		{
			foreach (FollowerBrain allBrain in FollowerBrain.AllBrains)
			{
				if (allBrain?.Info != null && allBrain.Info.ID == item)
				{
					list.Add(allBrain);
					break;
				}
			}
		}
		if (list.Count == 0)
		{
			if (!_loggedEmptyAudience)
			{
				_loggedEmptyAudience = true;
				MpLog.Info($"none of {MpSession.PeerName}'s {Audience.Count} attendee(s) exist here; picking our own congregation");
			}
			return false;
		}
		result = list;
		return true;
	}

	public static bool BeforeMenuShown(UIFollowerSelectMenuController menu)
	{
		if (!ReplayActive || (UnityEngine.Object)(object)menu == null)
		{
			return true;
		}
		menu.gameObject.SetActive(value: false);
		_pendingMenu = menu;
		TryApply();
		return false;
	}

	public static void MenuShown(UIFollowerSelectMenuController menu)
	{
		if (!_localActive || !MpSession.Connected || (UnityEngine.Object)(object)menu == null)
		{
			return;
		}
		menu.OnFollowerSelected = (Action<FollowerInfo>)Delegate.Combine(menu.OnFollowerSelected, (Action<FollowerInfo>)((FollowerInfo info) =>
		{
			if (_localActive && info != null)
			{
				int id = info.ID;
				MpSession.Send(MsgId.RitualTarget, (NetWriter w) =>
				{
					w.WriteInt(id);
				}, reliable: true);
				MpLog.Info("ritual target " + info.Name + "; told " + MpSession.PeerName);
			}
		}));
		menu.OnCancel = (Action)Delegate.Combine(menu.OnCancel, (Action)(() =>
		{
			if (_localActive)
			{
				MpSession.Send(MsgId.RitualCancel, (NetWriter w) =>
				{
				}, reliable: true);
				MpLog.Info("ritual pick cancelled; told " + MpSession.PeerName);
			}
		}));
	}

	public static bool HandleChoiceIndicator(ChoiceIndicator indicator, ref Action choice1Callback, ref Action choice2Callback)
	{
		if (!MpSession.Connected || indicator == null)
		{
			return true;
		}
		if (_localActive)
		{
			Action orig1 = choice1Callback;
			Action orig2 = choice2Callback;
			choice1Callback = () =>
			{
				if (_localActive && MpSession.Connected)
				{
					MpSession.Send(MsgId.RitualTarget, (NetWriter w) =>
					{
						w.WriteInt(Choice1Code);
					}, reliable: true);
					MpLog.Info("ritual choice 1 picked; told " + MpSession.PeerName);
				}
				orig1?.Invoke();
			};
			choice2Callback = () =>
			{
				if (_localActive && MpSession.Connected)
				{
					MpSession.Send(MsgId.RitualTarget, (NetWriter w) =>
					{
						w.WriteInt(Choice2Code);
					}, reliable: true);
					MpLog.Info("ritual choice 2 picked; told " + MpSession.PeerName);
				}
				orig2?.Invoke();
			};
			return true;
		}
		if (!ReplayActive)
		{
			return true;
		}
		_pendingChoiceIndicator = indicator;
		_pendingChoice1 = choice1Callback;
		_pendingChoice2 = choice2Callback;
		indicator.gameObject.SetActive(value: false);
		TryApplyChoice();
		return false;
	}

	public static bool AltarInteractBlocked(StateMachine state)
	{
		if (state == null)
		{
			return false;
		}
		if (Slots.IsRemote(state.GetComponent<PlayerFarming>()))
		{
			if (ReplayActive)
			{
				return true;
			}
			if (Time.unscaledTime - _replayEndedAt < 2f || _needsPostReplayCleanup)
			{
				CleanupReplayedRitual();
				return true;
			}
			return false;
		}
		if (!MpSession.Connected)
		{
			return false;
		}
		if (Time.unscaledTime - _replayEndedAt < 1.5f || _needsPostReplayCleanup)
		{
			MpLog.Info(MpSession.PeerName + "'s ritual ended; the altar reopens for them, not here");
			CleanupReplayedRitual();
			return true;
		}
		if (!PeerAtAltar())
		{
			return false;
		}
		if (Time.unscaledTime >= _nextAltarNotice)
		{
			_nextAltarNotice = Time.unscaledTime + 3f;
			MpSession.Say(MpSession.PeerName + " is using the altar");
		}
		return true;
	}

	private static bool PeerAtAltar()
	{
		if (ReplayActive || RoutineReplay.Active != null)
		{
			return true;
		}
		if (ChoiceMenuSync.PeerChoosing && PlayerFarming.Location == FollowerLocation.Church)
		{
			return true;
		}
		return false;
	}

	private static void OnStart(NetReader reader)
	{
		int rawWire = reader.ReadInt();
		bool isSermon = rawWire == SermonWireMarker;
		UpgradeSystem.Type type = isSermon ? UpgradeSystem.Type.Count : (UpgradeSystem.Type)ApiParity.FromWire(TypeName, rawWire);
		int seed = reader.ReadInt();
		ushort num = reader.ReadUShort();
		List<int> list = new List<int>(num);
		for (int i = 0; i < num; i++)
		{
			list.Add(reader.ReadInt());
		}
		if (!MpSession.Connected)
		{
			return;
		}
		RoutineReplay.Finish(isSermon ? "Sermon started" : $"{type} started", forceCleanup: true);
		if (ReplayActive && !isSermon && _lastReplayType == type && Time.frameCount - _lastReplayFrame <= 2)
		{
			MpLog.Info($"{type} arrived twice; keeping the replay already running");
			return;
		}
		Interaction_TempleAltar instance = Interaction_TempleAltar.Instance;
		PlayerFarming remote = Slots.Remote;
		if (instance == null || remote == null || remote.state == null)
		{
			MpLog.Info($"no altar here to replay {(isSermon ? "Sermon" : type.ToString())}");
			return;
		}
		if (ReplayActive)
		{
			MpLog.Warn($"{(isSermon ? "Sermon" : type.ToString())} arrived while another ritual is still replaying");
			ForceStopCurrentRitual(instance);
			Restore();
		}
		Audience.Clear();
		Audience.AddRange(list);
		Checkpoints.ReplayStarted();
		_replaySeq++;
		_needsPostReplayCleanup = true;
		_lastReplayType = type;
		_lastReplayFrame = Time.frameCount;
		_actor = remote;
		_previousInstance = PlayerFarming.Instance;
		PlayerFarming.Instance = remote;
		instance.playerFarming = remote;
		instance.state = remote.state;
		ReplayActive = true;
		Replaying = true;
		InteractSync.Replaying = true;
		_useAudience = true;
		try
		{
			GameManager.GetInstance()?.OnConversationNew(SetPlayerInactive: false, SnapLetterBox: false, remote);
			UnityEngine.Random.InitState(seed);
			if (isSermon)
			{
				SimulationManager.UnPause();
				SermonController sermon = instance.GetComponent<SermonController>();
				if (sermon != null)
				{
					sermon.Play(remote.state);
					MpLog.Info($"replayed {MpSession.PeerName}'s Sermon with {Audience.Count} attending (seed {seed})");
				}
				else
				{
					MpLog.Warn("no SermonController on altar to replay sermon");
					Restore();
				}
			}
			else
			{
				instance.PerformRitual(type);
				MpLog.Info($"replayed {MpSession.PeerName}'s {type} with {Audience.Count} attending (seed {seed})");
			}
			ReportAudience();
		}
		catch (Exception ex)
		{
			MpLog.Warn($"replaying {(isSermon ? "Sermon" : type.ToString())}: {ex.Message}");
			Restore();
			CleanupReplayedRitual();
		}
		finally
		{
			Replaying = false;
			InteractSync.Replaying = false;
		}
	}

	private static void OnTarget(NetReader reader)
	{
		int item = reader.ReadInt();
		if (!ReplayActive)
		{
			return;
		}
		if (item == Choice1Code || item == Choice2Code)
		{
			PendingChoices.Enqueue(item);
			TryApplyChoice();
			return;
		}
		PendingTargets.Enqueue(item);
		TryApply();
	}

	private static void OnCancel(NetReader reader)
	{
		if (ReplayActive)
		{
			PendingTargets.Enqueue(-1);
			TryApply();
		}
	}

	private static void OnRitualFinished(NetReader reader)
	{
		bool cancelled = reader.ReadBool();
		if (!MpSession.Connected)
		{
			return;
		}
		if (!ReplayActive)
		{
			if (_needsPostReplayCleanup)
			{
				CleanupReplayedRitual();
			}
			return;
		}
		int seq = _replaySeq;
		if (NetRunner.Instance != null)
		{
			NetRunner.Instance.StartCoroutine(WaitForReplayedEndOrForceCleanup(seq, cancelled));
		}
		else
		{
			ForceStopCurrentRitual(Interaction_TempleAltar.Instance);
			_replayEndedAt = Time.unscaledTime;
			Restore();
			CleanupReplayedRitual();
		}
	}

	private static IEnumerator WaitForReplayedEndOrForceCleanup(int seq, bool cancelled)
	{
		float until = Time.unscaledTime + (cancelled ? 1.5f : 4f);
		while (ReplayActive && _replaySeq == seq && Time.unscaledTime < until)
		{
			yield return null;
		}
		if (_replaySeq != seq)
		{
			yield break;
		}
		if (ReplayActive)
		{
			MpLog.Warn($"ritual replay lagged behind {MpSession.PeerName} (cancelled={cancelled}); forcing cleanup");
			ForceStopCurrentRitual(Interaction_TempleAltar.Instance);
			_replayEndedAt = Time.unscaledTime;
			Restore();
		}
		if (_needsPostReplayCleanup)
		{
			CleanupReplayedRitual();
		}
	}

	private static void ForceStopCurrentRitual(Interaction_TempleAltar altar)
	{
		if (altar == null)
		{
			return;
		}
		try
		{
			Ritual current = CurrentRitualField?.GetValue(altar) as Ritual;
			if (current != null)
			{
				current.StopAllCoroutines();
				UnityEngine.Object.Destroy(current);
				CurrentRitualField?.SetValue(altar, null);
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("stopping replayed ritual: " + ex.Message);
		}
	}

	private static void TryApply()
	{
		if (!((UnityEngine.Object)(object)_pendingMenu == null) && PendingTargets.Count != 0 && !(NetRunner.Instance == null))
		{
			NetRunner.Instance.StartCoroutine(ApplyDeferred());
		}
	}

	private static void TryApplyChoice()
	{
		if ((_pendingChoice1 == null && _pendingChoice2 == null) || PendingChoices.Count == 0 || NetRunner.Instance == null)
		{
			return;
		}
		NetRunner.Instance.StartCoroutine(ApplyChoiceDeferred());
	}

	private static IEnumerator ApplyChoiceDeferred()
	{
		yield return null;
		if ((_pendingChoice1 == null && _pendingChoice2 == null) || PendingChoices.Count == 0)
		{
			yield break;
		}
		int code = PendingChoices.Dequeue();
		Action cb = (code == Choice1Code) ? _pendingChoice1 : _pendingChoice2;
		_pendingChoiceIndicator = null;
		_pendingChoice1 = null;
		_pendingChoice2 = null;
		MpLog.Info($"ritual choice {(code == Choice1Code ? 1 : 2)} chosen by {MpSession.PeerName}");
		try
		{
			cb?.Invoke();
		}
		catch (Exception ex)
		{
			MpLog.Warn("applying ritual choice: " + ex.Message);
		}
	}

	private static IEnumerator ApplyDeferred()
	{
		yield return null;
		UIFollowerSelectMenuController pendingMenu = _pendingMenu;
		if ((UnityEngine.Object)(object)pendingMenu == null || PendingTargets.Count == 0)
		{
			yield break;
		}
		_pendingMenu = null;
		int num = PendingTargets.Dequeue();
		if (num < 0)
		{
			pendingMenu.OnCancel?.Invoke();
			MpLog.Info("ritual pick cancelled by the peer");
		}
		else
		{
			FollowerInfo followerInfo = FindInfo(num);
			if (followerInfo == null)
			{
				MpLog.Warn($"ritual target {num} is not known here; cancelling");
				pendingMenu.OnCancel?.Invoke();
			}
			else
			{
				if (followerInfo.SacrificialType == InventoryItem.ITEM_TYPE.NONE)
				{
					followerInfo.SacrificialType = InventoryItem.ITEM_TYPE.BLACK_GOLD;
				}
				pendingMenu.OnFollowerSelected?.Invoke(followerInfo);
				MpLog.Info("ritual target " + followerInfo.Name + " chosen by the peer");
			}
		}
		pendingMenu.OnHidden?.Invoke();
		UnityEngine.Object.Destroy(((Component)(object)pendingMenu).gameObject);
	}

	private static FollowerInfo FindInfo(int id)
	{
		Follower follower = FollowerManager.FindFollowerByID(id);
		if (follower?.Brain?._directInfoAccess != null)
		{
			return follower.Brain._directInfoAccess;
		}
		DataManager instance = DataManager.Instance;
		if (instance == null)
		{
			return null;
		}
		return Search(instance.Followers, id) ?? Search(instance.Followers_Dead, id) ?? Search(instance.Followers_Dissented, id) ?? Search(instance.Followers_Possessed, id) ?? Search(instance.Followers_Recruit, id);
	}

	private static FollowerInfo Search(List<FollowerInfo> roster, int id)
	{
		if (roster == null)
		{
			return null;
		}
		foreach (FollowerInfo item in roster)
		{
			if (item != null && item.ID == id)
			{
				return item;
			}
		}
		return null;
	}

	private static void ReportAudience()
	{
		int num = 0;
		int num2 = 0;
		int num3 = 0;
		string text = "";
		foreach (int item in Audience)
		{
			FollowerBrain followerBrain = null;
			foreach (FollowerBrain allBrain in FollowerBrain.AllBrains)
			{
				if (allBrain?.Info != null && allBrain.Info.ID == item)
				{
					followerBrain = allBrain;
					break;
				}
			}
			if (followerBrain == null)
			{
				num3++;
				continue;
			}
			if (followerBrain.Location == PlayerFarming.Location)
			{
				num++;
				continue;
			}
			num2++;
			if (text.Length == 0)
			{
				text = $" (e.g. {followerBrain.Info.Name} is in {followerBrain.Location}, task {followerBrain.CurrentTaskType})";
			}
		}
		MpLog.Info($"ritual audience here: {num} in {PlayerFarming.Location}, {num2} elsewhere, {num3} unknown{text}");
	}

	private static void OnRitualEnd(bool cancelled)
	{
		if (_localActive)
		{
			_localActive = false;
			if (MpSession.Connected)
			{
				MpSession.Send(MsgId.RitualFinished, (NetWriter w) =>
				{
					w.WriteBool(cancelled);
				}, reliable: true);
			}
		}
		if (ReplayActive)
		{
			int seq = _replaySeq;
			_replayEndedAt = Time.unscaledTime;
			Restore();
			if (NetRunner.Instance != null)
			{
				NetRunner.Instance.StartCoroutine(DelayedPostReplayCleanup(seq));
			}
			else
			{
				CleanupReplayedRitual();
			}
		}
	}

	private static IEnumerator DelayedPostReplayCleanup(int seq)
	{
		yield return new WaitForSecondsRealtime(1f);
		if (_replaySeq == seq && !ReplayActive && _needsPostReplayCleanup)
		{
			CleanupReplayedRitual();
		}
	}

	internal static void CleanupReplayedRitual()
	{
		if (!_needsPostReplayCleanup)
		{
			return;
		}
		_needsPostReplayCleanup = false;
		try
		{
			if (Ritual.FollowerToAttendSermon != null)
			{
				foreach (FollowerBrain f in Ritual.FollowerToAttendSermon)
				{
					if (f == null)
					{
						continue;
					}
					if (f.Info != null)
					{
						Follower follower = FollowerManager.FindFollowerByID(f.Info.ID);
						if (follower != null)
						{
							follower.ShowAllFollowerIcons();
							if (follower.Spine != null)
							{
								follower.Spine.UseDeltaTime = true;
							}
							follower.UseUnscaledTime = false;
							follower.OverridingOutfit = false;
							follower.ClearPath();
						}
					}
					if (f.CurrentTaskType == FollowerTaskType.AttendTeaching || f.CurrentTaskType == FollowerTaskType.AssistRitual)
					{
						f.CompleteCurrentTask();
					}
				}
				Ritual.FollowerToAttendSermon.Clear();
			}
			ChurchFollowerManager church = ChurchFollowerManager.Instance;
			if (church != null)
			{
				church.ClearAudienceBrains();
				church.DisableAllOverlays();
			}
			Interaction_TempleAltar altar = Interaction_TempleAltar.Instance;
			if (altar != null)
			{
				altar.Activated = false;
				altar.Interacted = false;
				altar.HasChanged = true;
				InitialInteractionField?.SetValue(altar, true);
				altar.ResetSprite();
				altar.SimpleSetCamera?.Reset();
				altar.CloseUpCamera?.Reset();
				altar.RitualCloseSetCamera?.Reset();
			}
			UIManager ui = MonoSingleton<UIManager>.Instance;
			if (ui != null)
			{
				ui.ForceBlockMenus = false;
				ui.ForceDisableSaving = false;
				ui.ForceBlockPause = false;
			}
			Time.timeScale = 1f;
			if (PlayerFarming.players != null)
			{
				foreach (PlayerFarming p in PlayerFarming.players)
				{
					if (p == null)
					{
						continue;
					}
					if (p.Spine != null)
					{
						p.Spine.UseDeltaTime = true;
					}
					if (p.state != null && !Slots.IsRemote(p))
					{
						p.state.LockStateChanges = false;
						if (p.state.CURRENT_STATE == StateMachine.State.InActive || p.state.CURRENT_STATE == StateMachine.State.CustomAnimation)
						{
							p.state.CURRENT_STATE = StateMachine.State.Idle;
						}
					}
				}
			}
			if (Slots.Local != null && (PlayerFarming.Instance == null || Slots.IsRemote(PlayerFarming.Instance)))
			{
				PlayerFarming.Instance = Slots.Local;
			}
			GameManager gm = GameManager.GetInstance();
			if (gm != null)
			{
				gm.CameraSetOffset(Vector3.zero);
				if (gm.CamFollowTarget != null)
				{
					gm.CamFollowTarget.DisablePlayerLook = false;
					gm.CamFollowTarget.enabled = true;
					gm.CamFollowTarget.SetOffset(Vector3.zero);
				}
				gm.OnConversationEnd();
			}
			BiomeConstants.Instance?.DepthOfFieldTween(0.15f, 8.7f, 26f, 0f, 0f);
			MpLog.Info("cleaned up state after replayed ritual");
		}
		catch (Exception ex)
		{
			MpLog.Warn("cleaning up replayed ritual: " + ex.Message);
		}
	}

	private static void Restore()
	{
		ReplayActive = false;
		_useAudience = false;
		_loggedEmptyAudience = false;
		Audience.Clear();
		if (_actor != null && PlayerFarming.Instance == _actor && _previousInstance != null)
		{
			PlayerFarming.Instance = _previousInstance;
		}
		_actor = null;
		_previousInstance = null;
		if ((UnityEngine.Object)(object)_pendingMenu != null)
		{
			UnityEngine.Object.Destroy(((Component)(object)_pendingMenu).gameObject);
		}
		_pendingMenu = null;
		_pendingChoiceIndicator = null;
		_pendingChoice1 = null;
		_pendingChoice2 = null;
		PendingTargets.Clear();
		PendingChoices.Clear();
	}
}
