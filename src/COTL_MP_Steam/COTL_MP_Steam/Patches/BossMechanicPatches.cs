using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Spine.Unity;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class BossMechanicPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemyDeathCatEyesManager), "Update")]
	private static bool EyesFollowTheHost()
	{
		return !MpSession.IsClient;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FirstMiniBossIntro), "OnEnable")]
	private static bool GuardFirstMiniBossIntroOnEnable(FirstMiniBossIntro __instance)
	{
		if (__instance == null)
		{
			return false;
		}
		if (__instance.GetComponentInParent<MiniBossController>() == null)
		{
			if (__instance.goopFloorParticle != null)
			{
				__instance.goopSkeletonAnimation = __instance.goopFloorParticle.GetComponent<SkeletonAnimation>();
			}
			return false;
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(SimpleSpineEventListener), "HandleAnimationStateEvent")]
	private static bool PuppetsIgnoreSpineEvents(SimpleSpineEventListener __instance)
	{
		if (!MpSession.IsClient || __instance == null)
		{
			return true;
		}
		UnitObject componentInParent = __instance.GetComponentInParent<UnitObject>();
		if (componentInParent == null || !EnemySync.IsPuppet(componentInParent))
		{
			return true;
		}
		Diagnostics.Count("event-blocked");
		return false;
	}
}
