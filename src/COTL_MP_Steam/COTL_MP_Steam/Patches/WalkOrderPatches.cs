using System;
using System.Collections;
using COTL_MP_Steam.Session;
using MMTools;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

// Hub scenes (Hub-Shore, Woolhaven, etc.) walk every player in via DelayPlayerGoToAndStop.
// Restrict to each MoveNext call so remote puppets stay driven by network snapshots instead of
// walking ahead locally and diverging from the real peer.
[HarmonyPatch(typeof(HubManager), "DelayPlayerGoToAndStop", MethodType.Enumerator)]
internal static class HubEntryWalk
{
	internal static bool Running { get; private set; }

	[HarmonyPrefix]
	private static void Enter(out bool __state)
	{
		__state = Running;
		Running = MpSession.Connected;
	}

	[HarmonyFinalizer]
	private static void Leave(bool __state) => Running = __state;
}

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
		if (FirstEntryWalk.Running || DungeonSync.InPlacePlayer || HubEntryWalk.Running)
		{
			if (MpSession.Connected && Slots.IsRemote(__instance) && __instance.GoToAndStopping)
			{
				// Let snapshots drive the puppet. Its vanilla path cannot finish reliably with
				// the controller disabled. Keep its gameplay callback until the local entry ends.
				Action onArrival = HubEntryWalk.Running ? null : __instance.GoToCallback;
				__instance.AbortGoTo(InvokeAbortCallback: false);
				if (onArrival != null)
					__instance.StartCoroutine(FinishEntry(onArrival, MpSession.RoomEpoch, FirstEntryWalk.Running));
			}
			return;
		}
		PlayerSync.PeerGoToAndStop(__instance, TargetPosition, LookToObject, IdleOnEnd, DisableCollider, maxDuration, forcePositionOnTimeout);
	}

	private static IEnumerator FinishEntry(Action onArrival, uint epoch, bool firstEntry)
	{
		// The goat's first walk is scheduled 0.25 scaled seconds after the lamb's.
		if (firstEntry) yield return new WaitForSeconds(0.3f);
		else yield return null;
		while (MpSession.Connected && MpSession.RoomEpoch == epoch && !SceneSync.HasPending)
		{
			PlayerFarming local = Slots.Local;
			if (local != null && !local.GoToAndStopping && !MMTransition.IsPlaying && !DungeonSync.InPlacePlayer)
			{
				onArrival();
				yield break;
			}
			yield return null;
		}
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
