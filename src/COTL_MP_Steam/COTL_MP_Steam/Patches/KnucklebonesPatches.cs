using System.Collections;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using KnuckleBones;
using src.UI.Menus;
using src.Utilities;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class KnucklebonesPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Knucklebones), "OnSecondaryInteract")]
	private static bool OnlyTheHostDeals(StateMachine state)
	{
		return KnucklebonesSync.GuestMayNotDeal(state);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_KnucklebonesBuilding), "OnSecondaryInteract")]
	private static bool OnlyTheHostDealsAtTheBuilding(StateMachine state)
	{
		return KnucklebonesSync.GuestMayNotDeal(state);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_Knucklebones), "OnSecondaryInteract")]
	private static void HostStartedCoop(Interaction_Knucklebones __instance, StateMachine state, bool __runOriginal)
	{
		if (__runOriginal)
		{
			KnucklebonesSync.LocalStartedCoop(__instance, state, building: false);
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_KnucklebonesBuilding), "OnSecondaryInteract")]
	private static void HostStartedCoopAtTheBuilding(Interaction_KnucklebonesBuilding __instance, StateMachine state, bool __runOriginal)
	{
		if (__runOriginal)
		{
			KnucklebonesSync.LocalStartedCoop(__instance, state, building: true);
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(KBGameScreen), "OnShowCompleted")]
	private static bool GuestWaitsForTheCoinFlip(KBGameScreen __instance)
	{
		return KnucklebonesSync.BeforeGameLoop(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(BoolUtilities), "RandomBool")]
	private static void ShareWhoRollsFirst(ref bool __result)
	{
		KnucklebonesSync.CoinFlipped(ref __result);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(KBGameScreen), "PerformTurn")]
	private static void GuestWaitsForTheRoll(KBGameScreen __instance, ref IEnumerator __result)
	{
		KnucklebonesSync.BeforeTurn(__instance, ref __result);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Dice), "RollRoutine")]
	private static void TheHostRollsForBoth(ref int luckyRoll)
	{
		KnucklebonesSync.BeforeRoll(ref luckyRoll);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(KBPlayer), "SelectTub")]
	private static void EachSidePicksItsOwnColumn(KBPlayer __instance, Dice dice, ref IEnumerator __result)
	{
		KnucklebonesSync.BeforeSelectTub(__instance, dice, ref __result);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIKnuckleBonesController), "OnMatchFinished")]
	private static void QuittingEndsItForBoth(UIKnuckleBonesController.KnucklebonesResult victory)
	{
		KnucklebonesSync.LocalFinished(victory);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIKnuckleBonesController), "OnHideCompleted")]
	private static void BoardClosed()
	{
		KnucklebonesSync.BoardClosed();
	}
}
