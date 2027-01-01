using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class DefaultPlayerPatches
{
	private static IEnumerable<MethodBase> TargetMethods()
	{
		return (from m in typeof(RewiredGameplayInputSource).GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
			where m.GetParameters().Any((ParameterInfo p) => p.Name == "playerFarming" && p.ParameterType == typeof(PlayerFarming))
			select m).Cast<MethodBase>();
	}

	[HarmonyPrefix]
	private static void DefaultToTheLocalPlayer(ref PlayerFarming playerFarming)
	{
		if (!(playerFarming != null) && MpSession.IsClient)
		{
			playerFarming = Slots.Local;
		}
	}
}
