using COTL_MP_Steam.Sync;
using HarmonyLib;
using Lamb.UI;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class ChoiceMenuPatches
{
	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIMenuBase), "Show")]
	private static void Shown(UIMenuBase __instance)
	{
		ChoiceMenuSync.LocalShown(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIMenuBase), "Hide")]
	private static void Hidden(UIMenuBase __instance)
	{
		ChoiceMenuSync.LocalHidden(__instance);
	}
}
