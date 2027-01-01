using COTL_MP_Steam.Sync;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class HazardPatches
{
	[HarmonyPostfix]
	[HarmonyPatch(typeof(SimpleSpineDeactivateAfterPlay), "Update")]
	private static void Playing(SimpleSpineDeactivateAfterPlay __instance)
	{
		if (__instance.Init)
		{
			HazardSync.LocalPlaying(__instance);
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(SimpleSpineDeactivateAfterPlay), "OnDisable")]
	private static void Stopped(SimpleSpineDeactivateAfterPlay __instance)
	{
		HazardSync.LocalStopped(__instance);
	}
}
