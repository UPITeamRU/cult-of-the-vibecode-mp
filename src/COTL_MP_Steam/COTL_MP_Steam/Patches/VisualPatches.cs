using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using FMOD.Studio;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class VisualPatches
{
	private static bool IsRemoteWeapon(PlayerWeapon weapon)
	{
		return MpSession.Connected && weapon != null && Slots.IsRemote(weapon.playerFarming);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(PlayerSpells), "CastSpell")]
	private static void CurseCast(PlayerSpells __instance, EquipmentType curseType, bool smallScale)
	{
		VisualSync.LocalCast(__instance, curseType, smallScale);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerWeapon), "HandleAnimationStateEvent")]
	private static bool PuppetsIgnoreWeaponAnimEvents(PlayerWeapon __instance)
	{
		return !IsRemoteWeapon(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerWeapon), "AttackDealDamage")]
	private static bool PuppetsDoNotDealWeaponDamage(PlayerWeapon __instance)
	{
		return !IsRemoteWeapon(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerWeapon), "CreateSwipe")]
	private static bool PuppetsDoNotCreateSwipe(PlayerWeapon __instance)
	{
		return !IsRemoteWeapon(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerWeapon), "ChainAttack")]
	private static bool PuppetsDoNotChainAttack(PlayerWeapon __instance)
	{
		return !IsRemoteWeapon(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerWeapon), "DoBlunderbussAttack")]
	private static bool PuppetsDoNotBlunderbussAttack(PlayerWeapon __instance, ref bool __result)
	{
		if (!IsRemoteWeapon(__instance))
		{
			return true;
		}
		__result = false;
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerWeapon), "DoAttack")]
	private static bool PuppetsDoNotStartAttack(PlayerWeapon __instance)
	{
		return !IsRemoteWeapon(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerWeapon), "ManualHit")]
	private static bool PuppetsDoNotManualHit(PlayerWeapon __instance)
	{
		return !IsRemoteWeapon(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(PlayerWeapon), "AttackDealDamage")]
	private static void Swiped(PlayerWeapon __instance)
	{
		VisualSync.LocalSwipe(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Projectile), "FixedUpdate")]
	private static void HostProjectile(Projectile __instance)
	{
		VisualSync.HostProjectileTick(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Projectile), "OnDisable")]
	private static void ProjectileGone(Projectile __instance)
	{
		VisualSync.ProjectileDisabled(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Health), "DealDamage")]
	private static bool MirroredEffectsDoNoHarm(GameObject Attacker)
	{
		return !VisualSync.IsMirrored(Attacker);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(AudioManager), "SetEventInstanceParameter")]
	private static bool GuardInvalidEventInstanceParam(EventInstance eventInstance)
	{
		return !MpSession.Active || eventInstance.isValid();
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(AudioManager), "PlayLoop")]
	private static bool GuardInvalidPlayLoop(EventInstance instance)
	{
		return !MpSession.Active || instance.isValid();
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(AudioManager), "StopLoop")]
	private static bool GuardInvalidStopLoop(EventInstance instance)
	{
		return !MpSession.Active || instance.isValid();
	}
}
