using COTL_MP_Steam.Sync;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class ShakePatches
{
	[HarmonyPostfix]
	[HarmonyPatch(typeof(CameraManager), "ShakeCameraForDuration")]
	private static void Shook(float intensityMin, float intensityMax, float duration, bool StackShakes)
	{
		CameraSync.LocalShake(intensityMin, intensityMax, duration, StackShakes);
	}
}
