using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Session;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class DlcOwnershipPatches
{
	private static readonly Dictionary<MethodBase, uint> AppIds = new Dictionary<MethodBase, uint>();

	private static IEnumerable<MethodBase> TargetMethods()
	{
		DlcParity.Dlc[] known = DlcParity.Known;
		for (int i = 0; i < known.Length; i++)
		{
			DlcParity.Dlc dlc = known[i];
			MethodInfo methodInfo = AccessTools.Method(typeof(GameManager), dlc.AuthenticateMethod);
			if (methodInfo == null)
			{
				MpLog.Warn("GameManager." + dlc.AuthenticateMethod + " not found; " + dlc.Name + " will not mirror the host");
			}
			else
			{
				AppIds[methodInfo] = dlc.AppId;
				yield return methodInfo;
			}
		}
	}

	[HarmonyPrefix]
	private static bool MirrorHostOwnership(MethodBase __originalMethod, ref bool __result)
	{
		if (!DlcParity.MirroringHost || !AppIds.TryGetValue(__originalMethod, out var _))
		{
			return true;
		}
		__result = true;
		return false;
	}
}
