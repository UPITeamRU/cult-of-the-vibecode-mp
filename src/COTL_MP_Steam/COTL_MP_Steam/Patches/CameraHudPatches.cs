using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class CameraHudPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(CameraFollowTarget), "AddTarget")]
	private static bool FollowOnlyTheLocalPlayer(CameraFollowTarget __instance, ref GameObject g, ref float Weight)
	{
		if (!MpSession.Active || g == null)
		{
			return true;
		}

		PlayerFarming local = Slots.Local;
		bool isRemote = Slots.IsRemoteGameObject(g);

		if (isRemote)
		{
			if (local == null)
			{
				// Guest bootstrap before Slots.Local spawns: drop remote CameraBone silently
				// instead of letting the camera frame both players (fixes BUG-11 & 25x warning spam).
				return false;
			}
			GameObject localTarget = (local.CameraBone != null) ? local.CameraBone : local.gameObject;
			if (__instance != null && __instance.Contains(localTarget))
			{
				if (__instance.targets != null && __instance.targets.Count > 1)
				{
					Slots.PruneRemoteCameraTargets();
				}
				return false;
			}
			g = localTarget;
			Weight = 1f;
			return true;
		}

		if (local != null && FollowerCommandSync.SpotlightSuppressed(g))
		{
			g = (local.CameraBone != null) ? local.CameraBone : local.gameObject;
			Weight = 1f;
		}
		return true;
	}
}
