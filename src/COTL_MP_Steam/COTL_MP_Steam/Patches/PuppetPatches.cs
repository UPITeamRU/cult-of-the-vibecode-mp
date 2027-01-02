using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class PuppetPatches
{
	private static bool IsPuppetPart(Component part)
	{
		if (!MpSession.Active || part == null) return false;
		// With 3-4 players there is more than one puppet; every character that is not ours is a puppet.
		PlayerFarming owner = part.GetComponentInParent<PlayerFarming>(includeInactive: true);
		return owner != null && Slots.IsRemote(owner);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerController), "Update")]
	private static bool NoLocalMovement(PlayerController __instance)
	{
		return !IsPuppetPart(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerFarming), "DodgeRoll")]
	private static bool NoLocalRollOrBleat(PlayerFarming __instance, ref bool __result)
	{
		if (!Slots.IsRemote(__instance))
		{
			return true;
		}
		// Do not increment Diagnostics per frame here (PlayerFarming.Update polls DodgeRoll every frame).
		__result = false;
		return false;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(PlayerFarming), "BleatRoutine")]
	private static void NoteBleat(PlayerFarming __instance)
	{
		if (MpSession.Connected && !(__instance == null))
		{
			string arg;
			if (Slots.IsRemote(__instance))
			{
				arg = "other player's";
			}
			else
			{
				arg = ((Slots.Local == __instance) ? "local" : "unowned");
			}
			int num = ((DataManager.Instance != null) ? DataManager.Instance.PlayerVisualFleece : (-1));
			MpLog.Info($"bleat started on the {arg} character (isLamb {__instance.isLamb} isGoat {__instance.IsGoat} " + $"playerID {__instance.playerID} fleece {num} slot {PlayerFarming.players.IndexOf(__instance)})");
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerWeapon), "Update")]
	private static bool NoLocalAttacks(PlayerWeapon __instance)
	{
		return !IsPuppetPart(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerSpells), "Update")]
	private static bool NoLocalSpells(PlayerSpells __instance)
	{
		return !IsPuppetPart(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerRelic), "Update")]
	private static bool NoLocalRelic(PlayerRelic __instance)
	{
		return !IsPuppetPart(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UnitObject), "FixedUpdate")]
	private static bool NoLocalPhysics(UnitObject __instance)
	{
		if (!IsPuppetPart(__instance))
		{
			return true;
		}
		// Allow UnitObject.FixedUpdate while a local scripted GoToAndStop is active on this puppet
		// (e.g., room-entry walk-in callbacks) so it reaches its waypoint instead of stalling.
		PlayerFarming owner = __instance.GetComponentInParent<PlayerFarming>(includeInactive: true);
		return owner != null && owner.GoToAndStopping;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UnitObject), "DoKnockBack", new[] { typeof(GameObject), typeof(float), typeof(float), typeof(bool) })]
	private static bool NoPuppetKnockback(UnitObject __instance) => !IsPuppetPart(__instance);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UnitObject), "DoKnockBack", new[] { typeof(float), typeof(float), typeof(float), typeof(bool) })]
	private static bool NoPuppetImpulse(UnitObject __instance) => !IsPuppetPart(__instance);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerController), "HitEffects")]
	private static bool NoPuppetHitMovement(PlayerController __instance, ref System.Collections.IEnumerator __result)
	{
		if (!IsPuppetPart(__instance)) return true;
		__result = Empty();
		return false;
	}

	private static System.Collections.IEnumerator Empty() { yield break; }

	[HarmonyPostfix]
	[HarmonyPatch(typeof(PlayerFarming), "CustomAnimation")]
	private static void ShareAnimation(PlayerFarming __instance, string Animation, bool Loop)
	{
		if (!PlayerSync.Replaying && !(__instance != Slots.Local))
		{
			PlayerSync.SendAnimation(Animation, Loop);
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(PlayerFarming), "CustomAnimationWithCallback")]
	private static void ShareAnimationWithCallback(PlayerFarming __instance, string Animation, bool Loop)
	{
		if (!PlayerSync.Replaying && !(__instance != Slots.Local))
		{
			PlayerSync.SendAnimation(Animation, Loop);
		}
	}
}
