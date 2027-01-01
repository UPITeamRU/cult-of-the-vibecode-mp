using COTL_MP_Steam.Sync;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class PodiumPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_WeaponSelectionPodium), "OnEnableInteraction")]
	private static void BeforePodiumEnabled(Interaction_WeaponSelectionPodium __instance)
	{
		PodiumSync.BeforePodiumEnable(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_WeaponSelectionPodium), "OnEnableInteraction")]
	private static void AfterPodiumEnabled(Interaction_WeaponSelectionPodium __instance)
	{
		PodiumSync.AfterPodiumEnable(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_WeaponSelectionPodium), "OnInteract")]
	private static void Taken(Interaction_WeaponSelectionPodium __instance, StateMachine state)
	{
		PodiumSync.LocalTook(__instance, state);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_WeaponSelectionPodium), "CheckWeaponLevel")]
	private static void ContentReady(Interaction_WeaponSelectionPodium __instance)
	{
		if (PodiumSync.Replaying)
		{
			return;
		}
		SharedRewards.PodiumReady(__instance);
		if (Session.MpSession.IsHost && PodiumSync.IsTwin(__instance))
		{
			PodiumSync.SendPodiumState(PodiumSync.ActionContentSync, __instance, 0);
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_WeaponSelectionPodium), "OnSecondaryInteract")]
	private static bool AllowGuestRerollSharedPodiums(Interaction_WeaponSelectionPodium __instance)
	{
		return SharedRewards.GuestMayResummon(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_Tarot), "DelayEffectsRoutine")]
	private static void OtherTarotCardGiven(TarotCards.TarotCard card, PlayerFarming playerFarming)
	{
		SharedRewards.LocalGaveTarot(card, playerFarming);
	}
}
