using System;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Lamb.UI;
using Lamb.UI.DeathScreen;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class CutscenePatches
{
	[HarmonyPostfix]
	[HarmonyPatch(typeof(GameManager), "OnConversationNew", new Type[]
	{
		typeof(bool),
		typeof(bool),
		typeof(bool),
		typeof(PlayerFarming)
	})]
	private static void ConversationNew(bool SetPlayerInactive, bool SnapLetterBox, bool showLetterBox)
	{
		CutsceneSync.HostNew(SetPlayerInactive, SnapLetterBox, showLetterBox);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(GameManager), "OnConversationNext", new Type[]
	{
		typeof(GameObject),
		typeof(float)
	})]
	private static void ConversationNext(GameObject Speaker, float Zoom, bool __runOriginal)
	{
		if (__runOriginal)
		{
			CutsceneSync.HostNext(Speaker, Zoom);
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(GameManager), "OnConversationEnd", new Type[]
	{
		typeof(bool),
		typeof(bool)
	})]
	private static void ConversationEnd(bool SetPlayerToIdle, bool ShowHUD)
	{
		CutsceneSync.HostEnd(SetPlayerToIdle, ShowHUD);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(LetterBox), "Show", new Type[] { typeof(bool) })]
	private static void LetterBoxShown(bool SnapLetterBox)
	{
		CutsceneSync.HostLetterBox(show: true, SnapLetterBox);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(LetterBox), "Hide", new Type[] { typeof(bool) })]
	private static void LetterBoxHidden(bool ShowHUD)
	{
		CutsceneSync.HostLetterBox(show: false, ShowHUD);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIBossHUD), "Play")]
	private static void BossHudShown(Health boss, string name)
	{
		EnemySync.MarkBoss(boss);
		CutsceneSync.HostBossHud(boss, name);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIBossHUD), "Hide")]
	private static void BossHudHidden()
	{
		CutsceneSync.HostBossHudHidden();
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIManager), "ShowDeathScreenOverlay", new Type[] { typeof(UIDeathScreenOverlayController.Results) })]
	private static void DeathScreenShown(UIDeathScreenOverlayController.Results result)
	{
		CutsceneSync.HostDeathScreen(result);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIManager), "ShowDeathScreenOverlay", new Type[]
	{
		typeof(UIDeathScreenOverlayController.Results),
		typeof(int)
	})]
	private static void DeathScreenShownWithLevels(UIDeathScreenOverlayController.Results result)
	{
		CutsceneSync.HostDeathScreen(result);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(PlayerController), "OnDie")]
	private static void PlayerDied(PlayerController __instance)
	{
		if (!(__instance.state == null) && __instance.state.CURRENT_STATE == StateMachine.State.GameOver)
		{
			CutsceneSync.HostPartyWipe(__instance.playerFarming);
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(RespawnRoomManager), "Play")]
	private static void RespawnRoomEntered()
	{
		CutsceneSync.HostRespawnRoom();
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(RespawnRoomManager), "FollowerConsumed")]
	private static void RespawnRoomLeft()
	{
		CutsceneSync.HostRespawnDone();
	}
}
