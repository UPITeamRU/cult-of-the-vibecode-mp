using System;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class EnemyPuppetPatches
{
	private static readonly string[] Names = new string[4] { "Start", "Update", "FixedUpdate", "LateUpdate" };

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
			string[] names = Names;
			foreach (string text in names)
			{
				if (!(type.Name == "FrogBossTongue") || !(text == "LateUpdate"))
				{
					MethodInfo method = type.GetMethod(text, BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
					if (method != null && !method.IsAbstract)
					{
						yield return method;
					}
				}
			}
		}
	}

	[HarmonyPrefix]
	private static bool PuppetsDoNotThink(UnitObject __instance)
	{
		if (__instance == null)
		{
			return true;
		}
		if (!EnemySync.IsPuppet(__instance))
		{
			return !AllySync.IsPuppet(__instance);
		}
		return false;
	}
}

[HarmonyPatch]
internal static class EnemyPuppetOnEnablePatches
{
	private static IEnumerable<MethodBase> TargetMethods()
	{
		Assembly assembly = typeof(UnitObject).Assembly;
		Type[] types = assembly.GetTypes();
		foreach (Type type in types)
		{
			if (type == typeof(UnitObject) || !typeof(UnitObject).IsAssignableFrom(type) || typeof(PlayerFarming).IsAssignableFrom(type))
			{
				continue;
			}
			MethodInfo method = type.GetMethod("OnEnable", BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
			if (method != null && !method.IsAbstract && !method.ContainsGenericParameters)
			{
				yield return method;
			}
		}
	}

	[HarmonyPrefix]
	private static void MarkPuppetBeforeSubclassOnEnable(UnitObject __instance)
	{
		if (__instance == null)
		{
			return;
		}
		if (AllySync.IsSpawningPuppet)
		{
			AllySync.MarkPuppetEarly(__instance);
			return;
		}
		EnemySync.MarkGuestPuppetEarly(__instance);
	}
}

[HarmonyPatch]
internal static class EnemyPuppetOnHitPatches
{
	private static IEnumerable<MethodBase> TargetMethods()
	{
		Assembly assembly = typeof(UnitObject).Assembly;
		Type[] types = assembly.GetTypes();
		foreach (Type type in types)
		{
			if (type == typeof(UnitObject) || !typeof(UnitObject).IsAssignableFrom(type) || typeof(PlayerFarming).IsAssignableFrom(type))
			{
				continue;
			}
			MethodInfo[] methods = type.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			foreach (MethodInfo method in methods)
			{
				if (method.Name == "OnHit" && !method.IsAbstract && !method.ContainsGenericParameters && method.GetParameters().Length == 4)
				{
					yield return method;
				}
			}
		}
	}

	[HarmonyPrefix]
	private static bool PuppetsDoNotRunLocalOnHit(UnitObject __instance)
	{
		if (__instance == null)
		{
			return true;
		}
		return !EnemySync.IsPuppet(__instance) && !AllySync.IsPuppet(__instance);
	}
}

[HarmonyPatch]
internal static class EnemySpawnerPuppetPatches
{
	private static bool ShouldSuppressGuestSpawner(EnemySpawningEnemies spawner)
	{
		if (!MpSession.IsClient || !MpSession.Connected || spawner == null)
		{
			return false;
		}
		UnitObject unit = spawner.GetComponent<UnitObject>() ?? spawner.GetComponentInParent<UnitObject>();
		return unit == null || EnemySync.IsPuppet(unit) || EnemySync.IsEnemy(unit);
	}

	internal static bool HasLoadedSpawnAsset(EnemySpawningEnemies spawner)
	{
		if (spawner == null)
		{
			return false;
		}
		List<AsyncOperationHandle<GameObject>> assets = spawner.loadedAddressableAssets;
		return assets != null && assets.Count > 0 && assets[0].IsValid() && assets[0].Result != null;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemySpawningEnemies), "Update")]
	private static bool SuppressGuestSpawnerUpdate(EnemySpawningEnemies __instance)
	{
		if (ShouldSuppressGuestSpawner(__instance))
		{
			return false;
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemySpawningEnemies), "Spawn")]
	private static bool SuppressOrGuardSpawnerSpawn(EnemySpawningEnemies __instance)
	{
		if (ShouldSuppressGuestSpawner(__instance))
		{
			Diagnostics.Count("spawner-blocked");
			return false;
		}
		if (!HasLoadedSpawnAsset(__instance))
		{
			return false;
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemyRounds), "BeginCombat")]
	private static bool SuppressGuestEnemyRoundsBegin() => !(MpSession.IsClient && MpSession.Connected);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemyRoundsRandom), "Update")]
	private static bool SuppressGuestEnemyRoundsRandomUpdate() => !(MpSession.IsClient && MpSession.Connected);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemyRoundsRandom), "SpawnEnemies")]
	private static bool SuppressGuestEnemyRoundsRandomSpawn() => !(MpSession.IsClient && MpSession.Connected);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(SpawnEnemyOnDeath), "OnDie")]
	private static bool SuppressGuestSpawnEnemyOnDeath() => !(MpSession.IsClient && MpSession.Connected);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemySelfReviver), "Update")]
	private static bool SuppressGuestSelfReviverUpdate() => !(MpSession.IsClient && MpSession.Connected);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemySelfReviver), "Spawn")]
	private static bool SuppressGuestSelfReviverSpawn() => !(MpSession.IsClient && MpSession.Connected);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemyOnboarding), "OnboardEnemy")]
	private static bool SuppressGuestEnemyOnboarding() => !(MpSession.IsClient && MpSession.Connected);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemyStealth), "Start")]
	private static bool SuppressGuestEnemyStealthStart() => !(MpSession.IsClient && MpSession.Connected);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemyStealth), "Update")]
	private static bool SuppressGuestEnemyStealthUpdate() => !(MpSession.IsClient && MpSession.Connected);
}
