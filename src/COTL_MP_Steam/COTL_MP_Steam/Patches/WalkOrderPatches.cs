using System;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class WalkOrderPatches
{
	[HarmonyPostfix]
	[HarmonyPatch(typeof(PlayerFarming), "GoToAndStop", new Type[]
	{
		typeof(Vector3),
		typeof(GameObject),
		typeof(bool),
		typeof(bool),
		typeof(Action),
		typeof(float),
		typeof(bool),
		typeof(Action),
		typeof(bool),
		typeof(bool),
		typeof(bool),
		typeof(bool),
		typeof(Vector3?)
	})]
	private static void WalkOrder(PlayerFarming __instance, Vector3 TargetPosition, GameObject LookToObject, bool IdleOnEnd, bool DisableCollider, float maxDuration, bool forcePositionOnTimeout)
	{
		if (FirstEntryWalk.Running && Slots.IsRemote(__instance))
		{
			if (!DungeonSync.InPlacePlayer && __instance.GoToAndStopping)
				__instance.EndGoToAndStop();
			return;
		}
		PlayerSync.PeerGoToAndStop(__instance, TargetPosition, LookToObject, IdleOnEnd, DisableCollider, maxDuration, forcePositionOnTimeout);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(PlayerFarming), "EndGoToAndStop")]
	private static void WalkOrderEnded(PlayerFarming __instance)
	{
		if (FirstEntryWalk.Running)
			return;
		PlayerSync.PeerEndGoToAndStop(__instance);
	}
}
