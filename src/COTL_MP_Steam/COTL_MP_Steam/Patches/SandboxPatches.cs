using COTL_MP_Steam.Sync;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class SandboxPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(DungeonSandboxManager), "Start")]
	private static bool GuestWaitsForTheScenario(DungeonSandboxManager __instance)
	{
		return SandboxSync.GuestLoadsTheHostsScenario(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(DungeonSandboxManager), "LoadScenario")]
	private static void HostSharesTheScenario(ScenarioData data)
	{
		SandboxSync.HostLoaded(data);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(MiniBossManager), "Start")]
	private static void ShareTheMiniBoss(MiniBossManager __instance)
	{
		MiniBossSync.Chose(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(MiniBossManager), "Play")]
	private static bool BindTheChosenBossBeforeIntro(MiniBossManager __instance)
	{
		return MiniBossSync.BeforePlay(__instance);
	}
}
