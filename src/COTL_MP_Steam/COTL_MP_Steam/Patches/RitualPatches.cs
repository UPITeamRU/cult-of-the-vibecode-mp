using System;
using System.Collections;
using System.Collections.Generic;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Lamb.UI.FollowerSelect;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class RitualPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_TempleAltar), "PerformRitual")]
	private static void BeforePerformed(Interaction_TempleAltar __instance, UpgradeSystem.Type RitualType)
	{
		RitualSync.BeforeLocalPerformed(__instance, RitualType);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_TempleAltar), "PerformRitual")]
	private static void Performed(Interaction_TempleAltar __instance, UpgradeSystem.Type RitualType)
	{
		RitualSync.LocalPerformed(__instance, RitualType);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_TempleAltar), "WaitForPlayersToGetIntoPosition")]
	private static bool SinglePlayerAltarWalk(Interaction_TempleAltar __instance, Action callback, ref IEnumerator __result)
	{
		return !RitualSync.SinglePlayerAltarWalk(__instance, callback, ref __result);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Ritual), "GetFollowersAvailableToAttendSermon")]
	private static bool GuestUsesTheHostsAudience(ref List<FollowerBrain> __result)
	{
		return !RitualSync.UseRelayedAudience(ref __result);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_TempleAltar), "OnInteract")]
	private static bool NoAltarMenuForTheReplayedRitual(StateMachine state)
	{
		if (RitualSync.AltarInteractBlocked(state))
		{
			return false;
		}
		// BUG-09: Interaction_TempleAltar accesses PlayerFarming.Instance.PlayerDoctrineStone directly (L258/L521).
		// Ensure PlayerFarming.Instance has a valid PlayerDoctrineStone when Guest opens the altar.
		if (PlayerFarming.Instance != null && PlayerFarming.Instance.PlayerDoctrineStone == null && PlayerFarming.players != null && PlayerFarming.players.Count > 0 && PlayerFarming.players[0] != null)
		{
			PlayerFarming.Instance.PlayerDoctrineStone = PlayerFarming.players[0].PlayerDoctrineStone;
		}
		return true;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(SermonController), "Play")]
	private static void SermonStarted(SermonController __instance, StateMachine state)
	{
		RitualSync.LocalSermonStarted(__instance, state);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(SermonController), "PlayerUpgrade")]
	private static bool SkipSermonUpgradeTreeOnReplay(ref IEnumerator __result)
	{
		if (!RitualSync.ReplayActive)
		{
			return true;
		}
		__result = EmptyYield();
		return false;
	}

	private static IEnumerator EmptyYield()
	{
		yield return new WaitForSecondsRealtime(0.2f);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIFollowerSelectMenuController), "Show", new Type[]
	{
		typeof(List<FollowerSelectEntry>),
		typeof(bool),
		typeof(UpgradeSystem.Type),
		typeof(bool),
		typeof(bool),
		typeof(bool),
		typeof(bool),
		typeof(bool)
	})]
	private static bool PeerPicksForReplayedRituals(UIFollowerSelectMenuController __instance)
	{
		return RitualSync.BeforeMenuShown(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIFollowerSelectMenuController), "Show", new Type[]
	{
		typeof(List<FollowerSelectEntry>),
		typeof(bool),
		typeof(UpgradeSystem.Type),
		typeof(bool),
		typeof(bool),
		typeof(bool),
		typeof(bool),
		typeof(bool)
	})]
	private static void ForwardTheLocalPick(UIFollowerSelectMenuController __instance, bool __runOriginal)
	{
		if (__runOriginal)
		{
			RitualSync.MenuShown(__instance);
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(ChoiceIndicator), "Show", new Type[]
	{
		typeof(string),
		typeof(string),
		typeof(Action),
		typeof(Action),
		typeof(Vector3),
		typeof(bool),
		typeof(bool),
		typeof(bool)
	})]
	private static bool SyncChoiceIndicator8(ChoiceIndicator __instance, ref Action choice1Callback, ref Action choice2Callback)
	{
		return RitualSync.HandleChoiceIndicator(__instance, ref choice1Callback, ref choice2Callback);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(ChoiceIndicator), "Show", new Type[]
	{
		typeof(string),
		typeof(string),
		typeof(string),
		typeof(string),
		typeof(Action),
		typeof(Action),
		typeof(Vector3),
		typeof(bool),
		typeof(bool),
		typeof(bool)
	})]
	private static bool SyncChoiceIndicator10(ChoiceIndicator __instance, ref Action choice1Callback, ref Action choice2Callback)
	{
		return RitualSync.HandleChoiceIndicator(__instance, ref choice1Callback, ref choice2Callback);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(SermonController), "SacrificeLevelUp")]
	private static bool SkipSacrificeLevelUpOnReplay(Action Callback, ref IEnumerator __result)
	{
		if (!RitualSync.ReplayActive)
		{
			return true;
		}
		__result = InvokeCallbackNextFrame(Callback);
		return false;
	}

	private static IEnumerator InvokeCallbackNextFrame(Action callback)
	{
		yield return null;
		callback?.Invoke();
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FollowerRecruit), "DoRecruit")]
	private static bool SkipReindoctrinateMenuOnReplay(bool customise, bool newRecruit)
	{
		if (RitualSync.ReplayActive && customise && !newRecruit)
		{
			return false;
		}
		return true;
	}
}
