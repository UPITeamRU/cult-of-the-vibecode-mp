using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class EnemyPuppetRoutinePatches
{
	private static IEnumerable<MethodBase> TargetMethods()
	{
		Assembly assembly = typeof(UnitObject).Assembly;
		Type[] types = assembly.GetTypes();
		foreach (Type type in types)
		{
			if (!typeof(UnitObject).IsAssignableFrom(type) || typeof(PlayerFarming).IsAssignableFrom(type))
			{
				continue;
			}
			MethodInfo[] methods = type.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			foreach (MethodInfo methodInfo in methods)
			{
				if (!methodInfo.IsAbstract && !methodInfo.ContainsGenericParameters && !(methodInfo.ReturnType != typeof(IEnumerator)))
				{
					yield return methodInfo;
				}
			}
		}
	}

	private static IEnumerator Nothing()
	{
		yield break;
	}

	[HarmonyPrefix]
	private static bool PuppetsDoNotAct(UnitObject __instance, ref IEnumerator __result)
	{
		if (HealthSync.Bypass || (!EnemySync.IsPuppet(__instance) && !AllySync.IsPuppet(__instance)))
		{
			return true;
		}
		Diagnostics.Count("routine-blocked");
		__result = Nothing();
		return false;
	}
}

[HarmonyPatch]
internal static class EnemySpawnerRoutinePatches
{
	private static IEnumerator Nothing()
	{
		yield break;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemySpawningEnemies), "SpawnRoutine")]
	private static bool SuppressOrGuardSpawnRoutine(EnemySpawningEnemies __instance, ref IEnumerator __result)
	{
		if (__instance == null)
		{
			__result = Nothing();
			return false;
		}
		if (MpSession.IsClient && MpSession.Connected)
		{
			Diagnostics.Count("spawner-blocked");
			__result = Nothing();
			return false;
		}
		if (!EnemySpawnerPuppetPatches.HasLoadedSpawnAsset(__instance))
		{
			__result = Nothing();
			return false;
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemyRounds), "SpawnNewEnemies")]
	private static bool SuppressGuestEnemyRoundsCoroutine(ref IEnumerator __result)
	{
		if (MpSession.IsClient && MpSession.Connected)
		{
			__result = Nothing();
			return false;
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemyOnboarding), "SpawnPossessedFollower")]
	private static bool SuppressGuestOnboardingFollower(ref IEnumerator __result)
	{
		if (MpSession.IsClient && MpSession.Connected)
		{
			__result = Nothing();
			return false;
		}
		return true;
	}
}
