using COTL_MP_Steam.Session;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch(typeof(GameManager))]
internal static class DlcCheckPatches
{
	[HarmonyPrefix]
	[HarmonyPatch("CheckDLCStatus")]
	private static bool GuestKeepsHostDlcState()
	{
		if (!MpSession.IsClient)
		{
			return true;
		}
		MpLog.Info("skipping the DLC check on the guest; the host's save keeps its DLC state");
		return false;
	}
}
