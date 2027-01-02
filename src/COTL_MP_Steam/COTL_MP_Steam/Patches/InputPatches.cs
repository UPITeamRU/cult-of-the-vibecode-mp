using System;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using COTL_MP_Steam.UI;
using HarmonyLib;
using Lamb.UI;
using src.UI.Overlays.SermonXPOverlay;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch(typeof(InputSource))]
internal static class InputPatches
{
	private const int PauseAction = 17;

	private const int BleatAction = 58;

	private static bool MenuOpen
	{
		get
		{
			if (!MpSession.Active || UIMenuBase.ActiveMenus == null || UIMenuBase.ActiveMenus.Count == 0)
			{
				return false;
			}
			for (int i = 0; i < UIMenuBase.ActiveMenus.Count; i++)
			{
				UIMenuBase menu = UIMenuBase.ActiveMenus[i];
				if (menu == null)
				{
					continue;
				}
				// Gameplay minigame overlays (fishing, snowman, sermon skip) read RewiredGameplayInputSource!
				if (menu is UIFishingOverlayController || menu is UIBuildSnowmanMinigameOverlayController || menu is UISermonXPOverlayController)
				{
					continue;
				}
				return true;
			}
			return false;
		}
	}

	private static bool Blocked(InputSource source, int action, PlayerFarming playerFarming)
	{
		if (DevBridge.ScriptedInput && source is RewiredGameplayInputSource)
		{
			return true;
		}
		if (Slots.IsRemote(playerFarming))
		{
			return true;
		}
		if (ChatBox.Typing)
		{
			return true;
		}
		if (source is RewiredGameplayInputSource && action != 17)
		{
			return MenuOpen;
		}
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch("GetButtonDown", new Type[]
	{
		typeof(int),
		typeof(PlayerFarming)
	})]
	private static bool NoBlockedButtonDown(InputSource __instance, int __0, PlayerFarming playerFarming, ref bool __result)
	{
		if (!Blocked(__instance, __0, playerFarming))
		{
			return true;
		}
		__result = false;
		return false;
	}

	[HarmonyPostfix]
	[HarmonyPatch("GetButtonDown", new Type[]
	{
		typeof(int),
		typeof(PlayerFarming)
	})]
	private static void NoteBleatPress(int __0, PlayerFarming playerFarming, bool __result)
	{
		if (__0 == 58 && __result && MpSession.Connected)
		{
			string text;
			if (playerFarming == null)
			{
				text = "main";
			}
			else
			{
				text = (Slots.IsRemote(playerFarming) ? "other player's" : "local");
			}
			MpLog.Info("bleat pressed for the " + text + " character");
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch("GetButtonHeld", new Type[]
	{
		typeof(int),
		typeof(PlayerFarming)
	})]
	private static bool NoBlockedButtonHeld(InputSource __instance, int __0, PlayerFarming playerFarming, ref bool __result)
	{
		if (!Blocked(__instance, __0, playerFarming))
		{
			return true;
		}
		__result = false;
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch("GetButtonUp", new Type[]
	{
		typeof(int),
		typeof(PlayerFarming)
	})]
	private static bool NoBlockedButtonUp(InputSource __instance, int __0, PlayerFarming playerFarming, ref bool __result)
	{
		if (!Blocked(__instance, __0, playerFarming))
		{
			return true;
		}
		__result = false;
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch("GetAxis", new Type[]
	{
		typeof(int),
		typeof(PlayerFarming)
	})]
	private static bool NoBlockedAxis(InputSource __instance, int __0, PlayerFarming playerFarming, ref float __result)
	{
		if (!Blocked(__instance, __0, playerFarming))
		{
			return true;
		}
		__result = 0f;
		return false;
	}
}
