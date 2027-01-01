using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class BossCleanupPatches
{
	private static IEnumerable<MethodBase> TargetMethods()
	{
		Type[] array = new Type[2]
		{
			typeof(MiniBossController),
			typeof(DoubleMinibossController)
		};
		for (int i = 0; i < array.Length; i++)
		{
			MethodInfo method = array[i].GetMethod("KillEnemiesDelay", BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
			if (method != null)
			{
				yield return method;
			}
		}
	}

	private static IEnumerator Nothing()
	{
		yield break;
	}

	[HarmonyPrefix]
	private static bool TheHostClearsTheBossRoom(ref IEnumerator __result)
	{
		if (!MpSession.IsClient || !MpSession.Connected)
		{
			return true;
		}
		Diagnostics.Count("killall-blocked");
		__result = Nothing();
		return false;
	}
}
