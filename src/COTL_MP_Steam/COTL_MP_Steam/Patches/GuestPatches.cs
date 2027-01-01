using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using src.UINavigator;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class GuestPatches
{
	[HarmonyPostfix]
	[HarmonyPatch(typeof(CoopManager), "Awake")]
	private static void KeepRemotePlayerOnSceneLoad(CoopManager __instance)
	{
		if (MpSession.Active)
		{
			__instance.temporaryDisableRemoval = true;
		}
	}

	// ToShip clears Instance and the roster immediately. The old player objects
	// may still receive Update before Unity finishes unloading the previous scene.
	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerFarming), "Update")]
	private static bool HasLivePlayer(PlayerFarming __instance)
	{
		return !MpSession.Active || (__instance != null && PlayerFarming.Instance != null && GameManager.GetInstance() != null && PlayerFarming.players != null && PlayerFarming.players.Count > 0);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(PlayerFarming), "Update")]
	private static void ThePeersCircleIsFaint(PlayerFarming __instance)
	{
		if (PlayerFarming.Instance == null || __instance == null) return;
		Presence.FadeRemoteIndicator(__instance);
		if (MpSession.Active)
		{
			if (CoopManager.Instance != null && !CoopManager.Instance.temporaryDisableRemoval)
			{
				CoopManager.Instance.temporaryDisableRemoval = true;
			}
			if (Slots.IsRemote(__instance) && CameraFollowTarget.Instance != null && CameraFollowTarget.Instance.targets != null && CameraFollowTarget.Instance.targets.Count > 1)
			{
				Slots.PruneRemoteCameraTargets();
			}
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UINavigatorNew), "AllowInputOnlyFromPlayer", MethodType.Setter)]
	private static void MenusListenToTheGuest(ref PlayerFarming value)
	{
		if (MpSession.Active && value != null && Slots.IsRemote(value) && Slots.Local != null)
		{
			value = Slots.Local;
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UINavigatorNew), "AllowInputOnlyFromPlayer", MethodType.Getter)]
	private static void MenusReadFromLocalPlayer(ref PlayerFarming __result)
	{
		if (MpSession.Active && __result != null && Slots.IsRemote(__result) && Slots.Local != null)
		{
			__result = Slots.Local;
		}
	}
}
