using HarmonyLib;
using Lamb.UI;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch(typeof(SkeletonAnimationLODGlobalManager), "Update")]
internal static class StartupPatches
{
	// At splash and scene teardown, vanilla reads IsPaused before UIManager exists.
	[HarmonyPrefix]
	private static bool HasUiManager() => MonoSingleton<UIManager>.Instance != null;
}
