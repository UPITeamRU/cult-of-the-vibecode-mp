using COTL_MP_Steam.Sync;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class EnemyPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(UnitObject), "OnEnable")]
	private static void MarkPuppetEarly(UnitObject __instance)
	{
		EnemySync.MarkGuestPuppetEarly(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UnitObject), "OnEnable")]
	private static void Registered(UnitObject __instance)
	{
		EnemySync.OnEnemyEnabled(__instance);
		AllySync.OnUnitEnabled(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UnitObject), "OnDisable")]
	private static void Unregistered(UnitObject __instance)
	{
		if (__instance == null)
		{
			return;
		}
		EnemySync.OnEnemyDisabled(__instance);
		AllySync.OnUnitDisabled(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UnitObject), "OnDie")]
	private static void Died(UnitObject __instance)
	{
		EnemySync.HostEnemyDied(__instance);
	}
}
