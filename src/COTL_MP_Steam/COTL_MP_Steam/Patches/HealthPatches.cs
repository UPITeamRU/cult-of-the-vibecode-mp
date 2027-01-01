using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class HealthPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Health), "DealDamage")]
	private static bool GuestForwardsDamage(Health __instance, float Damage, GameObject Attacker, Vector3 AttackLocation, bool BreakBlocking, Health.AttackTypes AttackType, Health.AttackFlags AttackFlags, ref bool __result)
	{
		StructureSync.LocalPlayerHit(Attacker);
		HealthSync.CountHit(__instance, Attacker);
		if (!HealthSync.GuestForwardsDamage(__instance, Damage, Attacker, AttackLocation, BreakBlocking, AttackType, AttackFlags))
		{
			return true;
		}
		__result = false;
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(HealthPlayer), "DealDamage")]
	private static bool GuestForwardsPlayerDamage(HealthPlayer __instance, float Damage, GameObject Attacker, Vector3 AttackLocation, bool BreakBlocking, Health.AttackTypes AttackType, Health.AttackFlags AttackFlags, ref bool __result)
	{
		if (!HealthSync.GuestForwardsDamage(__instance, Damage, Attacker, AttackLocation, BreakBlocking, AttackType, AttackFlags))
		{
			return true;
		}
		__result = false;
		return false;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(CoopManager), "KnockOutPlayer")]
	private static void KnockedOut(PlayerFarming playerFarming)
	{
		HealthSync.HostKnockedOut(playerFarming);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(CoopManager), "WakeKnockedOutPlayer")]
	private static bool BeforeRevived(PlayerFarming playerFarming, out bool __state)
	{
		__state = playerFarming != null &&
			(playerFarming.IsKnockedOut ||
			 (playerFarming.health != null && playerFarming.health.CurrentHP <= 0f));
		// Room completion and the open-door timer run independently on both peers.
		// A guest must wait for the host's Revived message before waking a downed player.
		return !__state || !MpSession.IsClient || !MpSession.Connected || HealthSync.Replaying;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(CoopManager), "SetWakeValues")]
	private static bool IgnoreStaleWake(PlayerFarming playerFarming)
	{
		// A queued 0.5 s callback from a previous wake can otherwise clear a newer KO.
		return !MpSession.Connected || playerFarming == null || !playerFarming.IsKnockedOut;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(CoopManager), "WakeKnockedOutPlayer")]
	private static void Revived(PlayerFarming playerFarming, float wakeUpHealth, bool __state)
	{
		if (__state)
		{
			HealthSync.HostRevived(playerFarming, wakeUpHealth);
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_CoopRevive), "OnInteract")]
	private static bool GuestAsksToRevive(Interaction_CoopRevive __instance)
	{
		return !HealthSync.GuestRequestsRevive(__instance.GetComponent<PlayerFarming>());
	}
}
