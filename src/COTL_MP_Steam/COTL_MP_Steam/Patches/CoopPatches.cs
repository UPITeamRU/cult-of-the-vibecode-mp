using System.Collections;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Rewired;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch(typeof(CoopManager))]
internal static class CoopPatches
{
	[HarmonyPrefix]
	[HarmonyPatch("RemovePlayerFromMenu")]
	private static bool KeepRemotePlayer()
	{
		if (MpSession.Active)
		{
			return Slots.AllowRemoval;
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch("GiveCoopCards")]
	private static bool SkipCoopCards(ref IEnumerator __result)
	{
		if (!MpSession.Active)
		{
			return true;
		}
		__result = Nothing();
		return false;
	}

	private static IEnumerator Nothing()
	{
		yield break;
	}

	[HarmonyPostfix]
	[HarmonyPatch("RefreshCoopPlayerRewired")]
	private static void GiveGuestTheirDevices()
	{
		if (!MpSession.Active || PlayerFarming.playersCount < 2)
		{
			return;
		}
		PlayerFarming playerFarming = PlayerFarming.players[0];
		PlayerFarming playerFarming2 = PlayerFarming.players[1];
		if (MpSession.IsClient)
		{
			playerFarming2.rewiredPlayer = ReInput.players.GetPlayer(0);
			playerFarming.rewiredPlayer = ReInput.players.GetPlayer(1);
			playerFarming2.canUseKeyboard = playerFarming2.rewiredPlayer.controllers.hasKeyboard;
			playerFarming.canUseKeyboard = false;
		}
		else if (MpSession.IsHost)
		{
			playerFarming2.canUseKeyboard = false;
		}
		Slots.PruneRemoteCameraTargets();
	}
}
