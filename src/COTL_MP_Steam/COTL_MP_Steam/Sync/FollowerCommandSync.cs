using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using HarmonyLib;
using Lamb.UI.FollowerInteractionWheel;
using src.UINavigator;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class FollowerCommandSync
{
	private const float ReplayWindow = 30f;

	private const float ArriveDistance = 1.25f;

	internal static bool Replaying;

	private static interaction_FollowerInteraction _localInteraction;

	private static int _localInteractionFollowerId = -1;

	public static bool HasActiveLocalInteraction => _localInteraction != null && (bool)_localInteraction && _localInteractionFollowerId >= 0;

	public static bool IsLocalTarget(Follower follower)
	{
		if (!HasActiveLocalInteraction || follower?.Brain?.Info == null)
		{
			return false;
		}
		return follower.Brain.Info.ID == _localInteractionFollowerId;
	}

	public static bool IsLocalInteraction(interaction_FollowerInteraction interaction)
	{
		return HasActiveLocalInteraction && interaction != null && interaction == _localInteraction;
	}

	public static void MarkLocalInteractionStarted(interaction_FollowerInteraction interaction)
	{
		if (interaction == null || interaction.follower?.Brain?.Info == null)
		{
			return;
		}
		int id = interaction.follower.Brain.Info.ID;
		_localInteraction = interaction;
		_localInteractionFollowerId = id;
		// Never let an old 30s replay timer suppress camera/commands on a follower the local player just interacted with!
		ReplayedUntil.Remove(id);
		ReplayedAt.Remove(id);
	}

	public static void MarkLocalInteractionClosed(interaction_FollowerInteraction interaction)
	{
		if (interaction == null || _localInteraction == interaction)
		{
			_localInteraction = null;
			_localInteractionFollowerId = -1;
		}
	}

	public static void ClearReplayedFor(Follower follower)
	{
		if (follower?.Brain?.Info != null)
		{
			int id = follower.Brain.Info.ID;
			ReplayedUntil.Remove(id);
			ReplayedAt.Remove(id);
		}
	}

	/// <summary>
	/// Prevents permanent camera/HUD/InActive lock when a follower is destroyed/leaves the cult
	/// mid-interaction (e.g. FollowerRosterSync.Remove or OnDestroy).
	/// </summary>
	public static void AbortLocalInteractionIfTarget(Follower follower)
	{
		if (!HasActiveLocalInteraction || follower == null)
		{
			return;
		}
		int id = follower.Brain?.Info?.ID ?? -1;
		bool match = (id >= 0 && id == _localInteractionFollowerId) || (_localInteraction != null && _localInteraction.follower == follower);
		if (!match)
		{
			return;
		}
		ForceAbortLocalInteraction("follower removed or destroyed mid-interaction");
	}

	public static void ForceAbortLocalInteraction(string reason)
	{
		interaction_FollowerInteraction ix = _localInteraction;
		_localInteraction = null;
		_localInteractionFollowerId = -1;
		try
		{
			if (ix != null && (bool)ix)
			{
				UIFollowerInteractionWheelOverlayController wheel = ix.followerInteractionWheelInstance;
				if (wheel != null)
				{
					try { wheel.Hide(immediate: true); } catch { }
					try { UnityEngine.Object.Destroy(wheel.gameObject); } catch { }
					ix.followerInteractionWheelInstance = null;
				}
				ix.StopAllCoroutines();
				if (ix.Task != null)
				{
					try { ix.Task.Abort(); } catch { }
					ix.Task = null;
				}
			}
			UIFollowerInteractionWheelOverlayController[] strayWheels = UnityEngine.Object.FindObjectsOfType<UIFollowerInteractionWheelOverlayController>(includeInactive: true);
			for (int i = 0; i < strayWheels.Length; i++)
			{
				if (strayWheels[i] != null)
				{
					try { strayWheels[i].Hide(immediate: true); } catch { }
					try { UnityEngine.Object.Destroy(strayWheels[i].gameObject); } catch { }
				}
			}
			if (MonoSingleton<UINavigatorNew>.Instance != null)
			{
				MonoSingleton<UINavigatorNew>.Instance.AllowInputOnlyFromPlayer = null;
				MonoSingleton<UINavigatorNew>.Instance.LockInput = false;
				MonoSingleton<UINavigatorNew>.Instance.LockNavigation = false;
			}
			PlayerFarming local = Slots.Local;
			if (local != null)
			{
				if (local.GoToAndStopping)
				{
					local.AbortGoTo();
				}
				if (local.state != null)
				{
					local.state.LockStateChanges = false;
					local.state.CURRENT_STATE = StateMachine.State.Idle;
				}
			}
			PlayerFarming.SetCollidersActive(collidersActive: true);
			BiomeConstants.Instance?.DepthOfFieldTween(0.15f, 8.7f, 26f, 0f, 0f);
			LetterBox.Hide(ShowHUD: true);
			GameManager gm = GameManager.GetInstance();
			if (gm != null)
			{
				if (gm.CamFollowTarget != null)
				{
					gm.CamFollowTarget.SnappyMovement = false;
					gm.CamFollowTarget.DisablePlayerLook = false;
					gm.CamFollowTarget.SetOffset(Vector3.zero);
					gm.CamFollowTarget.ClearAllTargets();
				}
				gm.CameraResetTargetZoom();
				gm.CameraSetOffset(Vector3.zero);
				gm.OnConversationEnd(SetPlayerToIdle: true, ShowHUD: true);
				if (local != null && gm.CamFollowTarget != null)
				{
					gm.CamFollowTarget.AddTarget(local.CameraBone != null ? local.CameraBone : local.gameObject, 1f);
				}
			}
			Slots.PruneRemoteCameraTargets();
			HUD_Manager.Instance?.Show(0);
			MpLog.Info("released local follower interaction cleanly (" + reason + ")");
		}
		catch (Exception ex)
		{
			MpLog.Warn("releasing local follower interaction: " + ex.Message);
		}
	}

	private const float SpotlightWindow = 10f;

	private const float SpendResendSeconds = 8f;

	private static readonly Dictionary<int, float> ReplayedUntil = new Dictionary<int, float>();

	private static readonly Dictionary<int, float> ReplayedAt = new Dictionary<int, float>();

	private static readonly HashSet<FollowerCommands> LocalOnly = new HashSet<FollowerCommands>
	{
		FollowerCommands.GiveWorkerCommand_2,
		FollowerCommands.MakeDemand,
		FollowerCommands.Gift,
		FollowerCommands.EatSomething,
		FollowerCommands.DrinkSomething,
		FollowerCommands.Surveillance,
		FollowerCommands.Ascend,
		FollowerCommands.ViewTraits,
		FollowerCommands.ChangeRole,
		FollowerCommands.Talk
	};

	private static readonly MethodInfo Finalized = AccessTools.Method(typeof(interaction_FollowerInteraction), "OnFollowerCommandFinalized");

	public static bool Suppressing
	{
		get
		{
			if (ReplayedUntil.Count == 0)
			{
				return false;
			}
			foreach (float value in ReplayedUntil.Values)
			{
				if (Time.unscaledTime < value)
				{
					return true;
				}
			}
			return false;
		}
	}

	private static bool SpendsItem(FollowerCommands command)
	{
		if (command == FollowerCommands.GiveLeaderItem)
		{
			return true;
		}
		string text = command.ToString();
		if (!text.StartsWith("Gift_"))
		{
			return text.StartsWith("Give_");
		}
		return true;
	}

	private static bool LeaderItemGone(int followerId)
	{
		FollowerLocation item = FollowerLocation.Dungeon1_1;
		InventoryItem.ITEM_TYPE itemType = InventoryItem.ITEM_TYPE.FLOWER_RED;
		switch (followerId)
		{
		case 99991:
			item = FollowerLocation.Dungeon1_2;
			itemType = InventoryItem.ITEM_TYPE.MUSHROOM_SMALL;
			break;
		case 99992:
			item = FollowerLocation.Dungeon1_3;
			itemType = InventoryItem.ITEM_TYPE.CRYSTAL;
			break;
		case 99993:
			item = FollowerLocation.Dungeon1_4;
			itemType = InventoryItem.ITEM_TYPE.SPIDER_WEB;
			break;
		case 100007:
			item = FollowerLocation.Dungeon1_5;
			itemType = InventoryItem.ITEM_TYPE.WOOL;
			break;
		}
		if (Inventory.GetItemQuantity(itemType) > 0)
		{
			return DataManager.Instance.SecretItemsGivenToFollower.Contains(item);
		}
		return true;
	}

	public static void Register()
	{
		MpSession.Register(MsgId.FollowerCommand, OnCommand);
		MpSession.OnStopped += () =>
		{
			ReplayedUntil.Clear();
			ReplayedAt.Clear();
			_localInteraction = null;
			_localInteractionFollowerId = -1;
		};
	}

	public static bool IsReplayed(Follower follower)
	{
		if (follower?.Brain?.Info == null)
		{
			return false;
		}
		if (ReplayedUntil.TryGetValue(follower.Brain.Info.ID, out var value))
		{
			return Time.unscaledTime < value;
		}
		return false;
	}

	public static bool IsReplayedSpeaker(GameObject speaker)
	{
		if (speaker == null || ReplayedUntil.Count == 0)
		{
			return false;
		}
		return IsReplayed(speaker.GetComponentInParent<Follower>());
	}

	public static bool SpotlightSuppressed(GameObject target)
	{
		if (target == null || ReplayedAt.Count == 0)
		{
			return false;
		}
		Follower componentInParent = target.GetComponentInParent<Follower>();
		if (componentInParent?.Brain?.Info == null)
		{
			return false;
		}
		if (ReplayedAt.TryGetValue(componentInParent.Brain.Info.ID, out var value))
		{
			return Time.unscaledTime - value < 10f;
		}
		return false;
	}

	public static void LocalFinalized(interaction_FollowerInteraction interaction, FollowerCommands[] commands)
	{
		// Only the guest sends commands. FollowerState/Move/Anim already carry the
		// host's results, including daily flags, traits, XP and group blessings.
		if (!MpSession.IsClient || Replaying || InteractSync.Replaying || !MpSession.Connected || interaction?.follower?.Brain?.Info == null || commands == null || commands.Length == 0 || Slots.IsRemote(interaction.playerFarming) || LocalOnly.Contains(commands[0]))
		{
			return;
		}
		int id = interaction.follower.Brain.Info.ID;
		string name = interaction.follower.Brain.Info.Name;
		MpSession.Send(MsgId.FollowerCommand, (NetWriter w) =>
		{
			w.WriteUInt(MpSession.RoomEpoch);
			w.WriteInt(id);
			w.WriteByte((byte)Mathf.Min(commands.Length, 255));
			for (int i = 0; i < commands.Length && i < 255; i++)
			{
				w.WriteInt((int)commands[i]);
			}
		}, reliable: true);
		MpLog.Info($"relayed {commands[0]} for {name} to {MpSession.PeerName}");
	}

	private static void OnCommand(NetReader reader)
	{
		uint epoch = reader.ReadUInt();
		int num = reader.ReadInt();
		byte b = reader.ReadByte();
		FollowerCommands[] array = new FollowerCommands[b];
		for (int i = 0; i < b; i++)
		{
			array[i] = (FollowerCommands)reader.ReadInt();
		}
		if (!MpSession.IsHost || !MpSession.Connected || epoch != MpSession.RoomEpoch || b == 0 || LocalOnly.Contains(array[0]))
		{
			return;
		}
		Follower follower = FollowerManager.FindFollowerByID(num);
		if (follower == null || !follower.gameObject.activeInHierarchy)
		{
			MpLog.Info($"follower {num} is not here to receive {array[0]}");
			return;
		}
		// Never clobber an active local interaction on the same follower!
		if (IsLocalTarget(follower))
		{
			MpLog.Info($"skipped remote {array[0]} while follower {num} is in a local interaction");
			return;
		}
		if (array[0] == FollowerCommands.GiveLeaderItem && LeaderItemGone(num))
		{
			MpLog.Info($"refused {MpSession.PeerName}'s {array[0]} on {follower.Brain?.Info?.Name}: no item left or already given");
			return;
		}
		interaction_FollowerInteraction interaction_FollowerInteraction2 = ((follower.Interaction_FollowerInteraction != null) ? follower.Interaction_FollowerInteraction : follower.GetComponent<interaction_FollowerInteraction>());
		PlayerFarming remote = Slots.Remote;
		if (interaction_FollowerInteraction2 == null || remote == null || remote.state == null || Finalized == null)
		{
			MpLog.Warn($"cannot replay {array[0]} on {follower.Brain?.Info?.Name}");
			return;
		}
		interaction_FollowerInteraction2.follower = follower;
		interaction_FollowerInteraction2.state = remote.state;
		interaction_FollowerInteraction2.playerFarming = remote;
		// BUG-14: PetFollower (interaction_FollowerInteraction.cs:2738) calls Task.GoToAndStop without
		// null-checking Task. Ensure Task is initialized before invoking OnFollowerCommandFinalized.
		if (follower.Brain != null && (interaction_FollowerInteraction2.Task == null || interaction_FollowerInteraction2.Task != follower.Brain.CurrentTask))
		{
			FollowerTask_ManualControl manualControl = new FollowerTask_ManualControl();
			follower.Brain.HardSwapToTask(manualControl);
			interaction_FollowerInteraction2.Task = manualControl;
		}
		ReplayedUntil[num] = Time.unscaledTime + ReplayWindow;
		ReplayedAt[num] = Time.unscaledTime;
		Replaying = true;
		InteractSync.Replaying = true;
		try
		{
			Finalized.Invoke(interaction_FollowerInteraction2, new object[1] { array });
			MpLog.Info($"replayed {MpSession.PeerName}'s {array[0]} on {follower.Brain.Info.Name}");
			if (SpendsItem(array[0]))
			{
				InventorySync.ResendSoon(8f);
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn($"replaying {array[0]} on {follower.Brain?.Info?.Name}: {(ex.InnerException ?? ex).Message}");
		}
		finally
		{
			Replaying = false;
			InteractSync.Replaying = false;
		}
		if (remote.GoToAndStopping && NetRunner.Instance != null)
		{
			NetRunner.Instance.StartCoroutine(FinishWalk(remote));
		}
	}

	private static IEnumerator FinishWalk(PlayerFarming actor)
	{
		float started = Time.unscaledTime;
		while (actor != null && actor.GoToAndStopping)
		{
			Vector3 forcePositionOnTimeoutTarget = actor.forcePositionOnTimeoutTarget;
			if ((actor.transform.position - forcePositionOnTimeoutTarget).sqrMagnitude < 1.5625f || Time.unscaledTime - started > actor.maxDuration)
			{
				actor.EndGoToAndStop();
				break;
			}
			yield return null;
		}
	}
}
