using COTL_MP_Steam.Sync;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class ObjectivePatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(ObjectiveManager), "UpdateObjective")]
	private static bool HostCompletesObjectives(ObjectivesData objective, ref bool __result)
	{
		if (!GuestMirror.Skip("objcheck"))
		{
			return true;
		}
		ObjectiveSync.ShowUpdated(objective);
		__result = false;
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(ObjectiveManager), "Update")]
	private static bool HostExpiresObjectives()
	{
		return !GuestMirror.Skip("objexpiry");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(ObjectivesData), "Failed")]
	private static bool HostFailsObjectives()
	{
		return !GuestMirror.Skip("objfail");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(ObjectiveManager), "OnObjectiveCompletedEvent")]
	private static bool HostAddsFollowUpObjectives()
	{
		return !GuestMirror.Skip("objfollowup");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(ObjectiveManager), "ObjectiveAdded")]
	private static bool HostAddsLinkedObjectives()
	{
		return !GuestMirror.Skip("objlinked");
	}
}
