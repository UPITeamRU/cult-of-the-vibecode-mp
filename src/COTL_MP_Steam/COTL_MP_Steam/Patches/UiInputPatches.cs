using System;
using COTL_MP_Steam.UI;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class UiInputPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(InputSource), "GetButtonDown", new Type[]
	{
		typeof(int),
		typeof(PlayerFarming)
	})]
	private static bool ButtonDown(InputSource __instance, ref bool __result)
	{
		return Pass(__instance, ref __result);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(InputSource), "GetButtonHeld", new Type[]
	{
		typeof(int),
		typeof(PlayerFarming)
	})]
	private static bool ButtonHeld(InputSource __instance, ref bool __result)
	{
		return Pass(__instance, ref __result);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(InputSource), "GetButtonUp", new Type[]
	{
		typeof(int),
		typeof(PlayerFarming)
	})]
	private static bool ButtonUp(InputSource __instance, ref bool __result)
	{
		return Pass(__instance, ref __result);
	}

	private static bool Pass(InputSource source, ref bool result)
	{
		if (!(source is RewiredGameplayInputSource) || !ModCanvas.PointerCaptured)
		{
			return true;
		}
		result = false;
		return false;
	}
}
