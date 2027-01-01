using COTL_MP_Steam.Session;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class CursePatches
{
	[HarmonyPostfix]
	[HarmonyPatch(typeof(PlayerSpells), "SlowMotionSpeed", MethodType.Getter)]
	private static void NoAimSlowMotionOnline(ref float __result)
	{
		if (MpSession.Connected)
		{
			__result = 1f;
		}
	}
}
