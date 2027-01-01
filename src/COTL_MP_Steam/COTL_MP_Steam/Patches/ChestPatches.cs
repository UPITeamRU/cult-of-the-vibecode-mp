using System.Collections;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class ChestPatches
{
	private const float LetterBoxDelay = 0.9f;

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Chest), "SpawnDissentingFollowerIE")]
	private static bool GuestSkipsDissenter(ref IEnumerator __result)
	{
		return Skip(ref __result, "a dissenting follower");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Chest), "SpawnMissionaryFollowerIE")]
	private static bool GuestSkipsMissionary(ref IEnumerator __result)
	{
		return Skip(ref __result, "a missionary follower");
	}

	private static bool Skip(ref IEnumerator __result, string what)
	{
		if (!MpSession.IsClient || !MpSession.Connected)
		{
			return true;
		}
		MpLog.Info("this chest rolled " + what + " but the host did not; leaving it to the host");
		__result = Release();
		return false;
	}

	private static IEnumerator Release()
	{
		yield return new WaitForSecondsRealtime(0.9f);
		if (!MMConversation.isPlaying)
		{
			GameManager instance = GameManager.GetInstance();
			if (instance != null)
			{
				instance.OnConversationEnd();
			}
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Chest), "Reveal")]
	private static bool GuestWaitsForTheHostsPayout(Interaction_Chest __instance)
	{
		return SharedRewards.GuestReveal(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Chest), "SelectReward")]
	private static void RewardRollsOnTheSharedStream(Interaction_Chest __instance, out object __state)
	{
		__state = SharedRewards.EnterPayoutStream(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_Chest), "SelectReward")]
	private static void RewardRolled(Interaction_Chest __instance)
	{
		SharedRewards.RewardSelected(__instance);
	}

	[HarmonyFinalizer]
	[HarmonyPatch(typeof(Interaction_Chest), "SelectReward")]
	private static void RewardStreamReturned(Interaction_Chest __instance, object __state)
	{
		SharedRewards.ExitPayoutStream(__instance, __state, finished: false);
	}
}
