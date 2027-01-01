using COTL_MP_Steam.Session;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class FollowerTaskPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(FollowerTask_Imprisoned), "OnEnd")]
	private static bool PrisonMayAlreadyBeGone(FollowerTask_Imprisoned __instance)
	{
		if (!MpSession.Active)
		{
			return true;
		}
		StructureBrain structureByID = StructureManager.GetStructureByID<StructureBrain>(__instance._prisonID);
		if (structureByID != null && structureByID.Data != null)
		{
			return true;
		}
		MpLog.Info($"imprisoned task ended after its prison {__instance._prisonID} was already removed; skipping the game's cleanup");
		return false;
	}
}
