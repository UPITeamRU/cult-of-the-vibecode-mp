using System;
using System.Collections;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class FollowerPatches
{
	private static int _remoteCameraDepth;

	// These routines start after walking to the NPC. The synchronous command
	// replay flag has already been restored by then. Scope camera suppression
	// to their own MoveNext calls so local input still works between frames.
	[HarmonyPostfix]
	[HarmonyPatch(typeof(interaction_FollowerInteraction), "BlessRoutine")]
	private static void RemoteBlessing(PlayerFarming playerToFace, ref IEnumerator __result)
	{
		if (MpSession.Connected && Slots.IsRemote(playerToFace))
			__result = WithoutRemoteCamera(__result);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(interaction_FollowerInteraction), "RomanceRoutine")]
	private static void RemoteRomance(interaction_FollowerInteraction __instance, ref IEnumerator __result)
	{
		if (MpSession.Connected && Slots.IsRemote(__instance.playerFarming))
			__result = WithoutRemoteCamera(__result);
	}

	private static IEnumerator WithoutRemoteCamera(IEnumerator routine)
	{
		using (routine as IDisposable)
		{
			while (true)
			{
				_remoteCameraDepth++;
				bool more;
				try { more = routine.MoveNext(); }
				finally { _remoteCameraDepth--; }
				if (!more)
					yield break;
				yield return routine.Current;
			}
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(GameManager), "AddPlayerToCamera")]
	private static bool SkipRemoteCameraTarget() => _remoteCameraDepth == 0;

	[HarmonyPrefix]
	[HarmonyPatch(typeof(GameManager), "CameraSetOffset")]
	private static bool SkipRemoteCameraOffset() => _remoteCameraDepth == 0;

	[HarmonyPrefix]
	[HarmonyPatch(typeof(interaction_FollowerInteraction), "OnInteract")]
	private static bool OnlyLocalPlayerOpensWheel(StateMachine state)
	{
		return !MpSession.Connected || (state != null && !Slots.IsRemoteGameObject(state.gameObject) && !ConversationSync.Replaying);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(interaction_FollowerInteraction), "OnInteract")]
	private static void LocalFollowerInteractStarted(interaction_FollowerInteraction __instance, StateMachine state, bool __runOriginal)
	{
		if (!__runOriginal || !MpSession.Connected || FollowerCommandSync.Replaying || InteractSync.Replaying || __instance == null)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		if (local != null && state != null && state.gameObject == local.gameObject)
		{
			FollowerCommandSync.MarkLocalInteractionStarted(__instance);
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(interaction_FollowerInteraction), "OnDestroy")]
	private static void LocalFollowerInteractDestroyed(interaction_FollowerInteraction __instance)
	{
		if (__instance != null && FollowerCommandSync.IsLocalInteraction(__instance))
		{
			FollowerCommandSync.ForceAbortLocalInteraction("interaction_FollowerInteraction destroyed");
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(FollowerRecruit), "OnRecruitFinished")]
	private static void Recruited(FollowerRecruit __instance)
	{
		FollowerSync.HostRecruited(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_Reindoctrinate), "OnRecruitFinished")]
	private static void Reindoctrinated(Interaction_Reindoctrinate __instance)
	{
		FollowerSync.HostReindoctrinated(__instance.sacrificeFollower);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(interaction_FollowerInteraction), "OnFollowerCommandFinalized")]
	private static void CommandFinalized(interaction_FollowerInteraction __instance, FollowerCommands[] followerCommands)
	{
		FollowerCommandSync.LocalFinalized(__instance, followerCommands);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(interaction_FollowerInteraction), "Close", new Type[]
	{
		typeof(bool),
		typeof(bool),
		typeof(bool)
	})]
	private static bool ReplayedCommandsDoNotReopenTheWheel(interaction_FollowerInteraction __instance, bool DoResetFollower, ref bool reshowMenu)
	{
		if (__instance == null || !MpSession.Connected)
		{
			return true;
		}
		// Close is called by delayed animation/adoration callbacks, long after
		// Replaying was restored. The peer never opened our camera or paused our UI.
		if (Slots.IsRemote(__instance.playerFarming) || FollowerCommandSync.IsReplayed(__instance.follower))
		{
			reshowMenu = false;
			FollowerCommandSync.ClearReplayedFor(__instance.follower);
			__instance.Activated = false;
			__instance.AutomaticallyInteract = false;
			if (DoResetFollower && __instance.follower?.Brain != null && __instance.follower.Brain.CurrentTask == __instance.Task)
			{
				__instance.ResetFollower();
			}
			return false;
		}
		if (FollowerCommandSync.IsLocalInteraction(__instance))
		{
			// If reshowMenu=true would be blocked by InteractLock, ObjectiveSync, or a missing/leaving follower,
			// Close() would skip OnConversationEnd() AND OnInteract() would abort -> permanent camera lock!
			if (reshowMenu && (__instance.follower == null || __instance.follower.Brain == null || !__instance.follower.gameObject.activeInHierarchy || InteractLock.BlockedByPeer(__instance) || ObjectiveSync.WouldRefuseGuest(__instance)))
			{
				reshowMenu = false;
			}
			if (!reshowMenu)
			{
				FollowerCommandSync.MarkLocalInteractionClosed(__instance);
			}
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(GameManager), "OnConversationNew", new Type[]
	{
		typeof(bool),
		typeof(bool),
		typeof(bool),
		typeof(PlayerFarming)
	})]
	private static bool NoConversationNewForReplayedCommands()
	{
		return !FollowerCommandSync.Replaying;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(GameManager), "OnConversationEnd", new Type[]
	{
		typeof(bool),
		typeof(bool)
	})]
	private static bool NoConversationEndForReplayedCommands()
	{
		return !FollowerCommandSync.Replaying;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(HUD_Manager), "ShowBW")]
	private static bool NoBwOverlayForReplayedCommands()
	{
		return !FollowerCommandSync.Replaying;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(GameManager), "OnConversationNext", new Type[]
	{
		typeof(GameObject),
		typeof(float)
	})]
	private static bool CameraStaysForReplayedCommands(GameObject Speaker)
	{
		if (_remoteCameraDepth > 0 || FollowerCommandSync.Replaying)
		{
			return false;
		}
		if (!FollowerCommandSync.IsReplayedSpeaker(Speaker))
		{
			return !ConversationSync.CameraElsewhere(Speaker);
		}
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(BiomeConstants), "DepthOfFieldTween")]
	private static bool NoBlurForReplayedCommands()
	{
		return !FollowerCommandSync.Replaying && !FollowerCommandSync.Suppressing;
	}

	/// <summary>
	/// BUG-14: Guard Follower.Resume() against KeyNotFoundException: 'Base' when Brain.Location
	/// is not currently registered in LocationManager.LocationManagers (e.g. Main Menu / Dungeon / DoorRoom).
	/// </summary>
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Follower), "Resume")]
	private static bool SafeFollowerResume(Follower __instance)
	{
		if (__instance?.Brain == null || LocationManager.LocationManagers == null)
		{
			return false;
		}
		if (!LocationManager.LocationManagers.ContainsKey(__instance.Brain.Location))
		{
			MpLog.Info($"skipped Follower.Resume() for {__instance.Brain.Info?.Name ?? "?"}: location {__instance.Brain.Location} not loaded");
			return false;
		}
		return true;
	}

	/// <summary>
	/// BUG-14: Guard FollowerManager.RecruitFollower against stale/ghost FollowerRecruit objects
	/// whose FollowerInfo was already removed from DataManager.Followers_Recruit by roster sync.
	/// </summary>
	[HarmonyPrefix]
	[HarmonyPatch(typeof(FollowerManager), "RecruitFollower")]
	private static bool SafeRecruitFollower(FollowerRecruit recruit)
	{
		if (recruit == null)
		{
			return false;
		}
		int id = recruit.Follower?.Brain?.Info?.ID ?? -1;
		DataManager dm = DataManager.Instance;
		if (id < 0 || dm?.Followers_Recruit == null)
		{
			return true;
		}
		bool exists = false;
		foreach (FollowerInfo r in dm.Followers_Recruit)
		{
			if (r != null && r.ID == id)
			{
				exists = true;
				break;
			}
		}
		if (!exists)
		{
			FollowerRosterSync.ClearLocalInteractorTarget(recruit);
			UnityEngine.Object.Destroy(recruit.gameObject);
			MpLog.Info($"skipped RecruitFollower on stale recruit {id} (already recruited)");
			return false;
		}
		return true;
	}

	/// <summary>
	/// BUG-14 &amp; Sleeping Follower Guard: Ensure Task is initialized before OnFollowerCommandFinalized
	/// for BOTH replayed commands AND local interactions on sleeping followers so PetFollower/Reeducate never NRE.
	/// </summary>
	[HarmonyPrefix]
	[HarmonyPatch(typeof(interaction_FollowerInteraction), "OnFollowerCommandFinalized")]
	private static void EnsureTaskForCommandReplay(interaction_FollowerInteraction __instance)
	{
		if (MpSession.Connected && __instance != null && __instance.Task == null && __instance.follower?.Brain != null)
		{
			FollowerTask_ManualControl manual = new FollowerTask_ManualControl();
			__instance.follower.Brain.HardSwapToTask(manual);
			__instance.Task = manual;
		}
	}
}
