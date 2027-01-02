using System.Collections;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Rewired;
using UnityEngine;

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

	// Vanilla sizes the puppet pool to two players; 3-4 player sessions need one slot per player.
	[HarmonyPostfix]
	[HarmonyPatch("Awake")]
	private static void GrowPuppetPool()
	{
		int want = PartySlots.MaxSupportedPlayers;
		if (CoopManager.AllPlayerGameObjects == null || CoopManager.AllPlayerGameObjects.Length >= want)
		{
			return;
		}
		GameObject[] grown = new GameObject[want];
		for (int i = 0; i < CoopManager.AllPlayerGameObjects.Length; i++)
		{
			grown[i] = CoopManager.AllPlayerGameObjects[i];
		}
		CoopManager.AllPlayerGameObjects = grown;
	}

	[HarmonyPostfix]
	[HarmonyPatch("RefreshCoopPlayerRewired")]
	private static void GiveGuestTheirDevices()
	{
		if (!MpSession.Active || PlayerFarming.playersCount < 2)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		for (int i = 0; i < PlayerFarming.playersCount; i++)
		{
			PlayerFarming player = PlayerFarming.players[i];
			if (player == null)
			{
				continue;
			}
			if (player == local)
			{
				// Every machine drives its own character with the first input device.
				player.rewiredPlayer = ReInput.players.GetPlayer(0);
				player.canUseKeyboard = true;
			}
			else
			{
				// Puppets of other machines never read input and never grab the keyboard.
				player.rewiredPlayer = ReInput.players.GetPlayer(Mathf.Min(i, ReInput.players.playerCount - 1));
				player.canUseKeyboard = false;
			}
		}
		Slots.PruneRemoteCameraTargets();
	}
}

// The shrine iterates every player in Update, but its vanilla animation cache has two entries.
[HarmonyPatch(typeof(Interaction_DLCShrine), "Update")]
internal static class ShrinePartyPatch
{
	[HarmonyPrefix]
	private static void GrowAnimationCache(ref int[] ___playerAnimsSet)
	{
		if (MpSession.Active && PlayerFarming.playersCount > (___playerAnimsSet?.Length ?? 0))
			System.Array.Resize(ref ___playerAnimsSet, PlayerFarming.playersCount);
	}
}
