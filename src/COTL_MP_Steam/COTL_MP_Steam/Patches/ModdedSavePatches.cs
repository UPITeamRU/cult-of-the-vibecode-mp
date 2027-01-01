using COTL_API.Saves;
using COTL_MP_Steam.Session;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch(typeof(ModdedSaveManager))]
internal static class ModdedSavePatches
{
	[HarmonyPrefix]
	[HarmonyPatch("SaveAndLoad_Save")]
	private static bool GuestNeverSavesModData()
	{
		return !MpSession.IsClient;
	}

	[HarmonyPrefix]
	[HarmonyPatch("SaveAndLoad_Saving")]
	private static bool GuestNeverWritesModData()
	{
		return !MpSession.IsClient;
	}
}
