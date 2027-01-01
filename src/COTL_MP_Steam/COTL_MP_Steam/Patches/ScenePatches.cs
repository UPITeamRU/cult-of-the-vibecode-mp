using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Lamb.UI;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class ScenePatches
{
	private static bool _guestPendingNewRun;

	private static FollowerLocation _guestNewRunLocation;

	private static float _guestNewRunAt = -100f;

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIWorldMapMenuController), "OnLocationSelected")]
	private static bool GuestCanSelectWorldMapLocation(UIWorldMapMenuController __instance, WorldMapIcon location)
	{
		if (!MpSession.IsClient || !MpSession.Connected || SceneSync.Replaying || location == null)
		{
			return true;
		}
		if (DataManager.Instance != null && location.Location == DataManager.Instance.CurrentLocation)
		{
			return true;
		}
		string sceneName = (location.Scene != null) ? location.Scene.SceneName : "";
		if (string.IsNullOrEmpty(sceneName))
		{
			return true;
		}
		bool pingOnly = Plugin.GuestCanTriggerDoors != null && !Plugin.GuestCanTriggerDoors.Value;
		if (__instance != null)
		{
			__instance.Hide(immediate: true);
		}
		SceneSync.GuestRequestScene(SceneSync.TriggerWorldMap, sceneName, (int)location.Location, Vector3.zero, pingOnly, ignoreMenus: true);
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(MMTransition), "Play")]
	private static bool GuestFollowsTheHost(MMTransition.TransitionType transitionType, string SceneToLoad, float Duration)
	{
		if (!MpSession.IsClient || SceneSync.Replaying)
		{
			return true;
		}
		if (string.IsNullOrEmpty(SceneToLoad) || SceneToLoad == MMTransition.NO_SCENE)
		{
			return true;
		}
		if (SceneToLoad == "Main Menu")
		{
			MpSession.Say("leave the session from the Multiplayer menu to return to the main menu");
			return false;
		}
		bool allowTrigger = Plugin.GuestCanTriggerDoors == null || Plugin.GuestCanTriggerDoors.Value;
		if (allowTrigger && MpSession.Connected)
		{
			bool hasNewRun = _guestPendingNewRun && (Time.unscaledTime - _guestNewRunAt) <= 3f;
			_guestPendingNewRun = false;
			if (SceneToLoad == "QuoteScreen")
			{
				SceneSync.GuestRequestScene(SceneSync.TriggerToShip, "Base Biome 1", (int)FollowerLocation.Base, Vector3.zero, pingOnly: false, ignoreMenus: true);
				return false;
			}
			int loc = hasNewRun ? (int)_guestNewRunLocation : (int)PlayerFarming.Location;
			SceneSync.GuestRequestGenericScene(SceneToLoad, loc, Duration, hasNewRun, transitionType);
			return false;
		}
		SceneSync.GuestRequestScene(SceneSync.TriggerGenericScene, SceneToLoad, (int)PlayerFarming.Location, Vector3.zero, pingOnly: true, ignoreMenus: true);
		MpSession.Say("asked " + MpSession.PeerName + " to travel to " + SceneToLoad);
		return false;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(MMTransition), "Play")]
	private static void HostAnnouncesTheScene(MMTransition.TransitionType transitionType, string SceneToLoad, float Duration)
	{
		SceneSync.HostPlayed(transitionType, SceneToLoad, Duration);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(GameManager), "NewRun")]
	private static bool OnlyTheHostStartsRuns(FollowerLocation location)
	{
		if (MpSession.IsClient)
		{
			if (SceneSync.Replaying)
			{
				return true;
			}
			_guestPendingNewRun = true;
			_guestNewRunLocation = location;
			_guestNewRunAt = Time.unscaledTime;
			return false;
		}
		return true;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(GameManager), "NewRun")]
	private static void HostStartedARun(FollowerLocation location)
	{
		SceneSync.HostNewRun(location);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(GameManager), "ToShip")]
	private static bool OnlyTheHostReturns(string Scene)
	{
		if (MpSession.IsClient && !SceneSync.Replaying)
		{
			if (MpSession.Connected)
			{
				string target = string.IsNullOrEmpty(Scene) ? "Base Biome 1" : Scene;
				bool pingOnly = Plugin.GuestCanTriggerDoors != null && !Plugin.GuestCanTriggerDoors.Value;
				SceneSync.GuestRequestScene(SceneSync.TriggerToShip, target, (int)FollowerLocation.Base, Vector3.zero, pingOnly, ignoreMenus: true);
			}
			return false;
		}
		SceneSync.HostToShip(inside: true);
		return true;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(GameManager), "ToShip")]
	private static void ReturnAnnounced()
	{
		SceneSync.HostToShip(inside: false);
	}
}
