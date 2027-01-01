using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Lamb.UI;
using Map;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class MapPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(MapManager), "GenerateNewMap")]
	private static bool GuestBuildsTheHostsMap(MapManager __instance, ref global::Map.Map __result)
	{
		return MapSync.GuestGenerate(__instance, ref __result);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(MapManager), "GenerateNewMap")]
	private static void HostSharesTheMap(MapManager __instance)
	{
		MapSync.HostGenerated(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(MapManager), "ShowMap")]
	private static bool DoNotStackMaps(MapManager __instance, ref UIAdventureMapOverlayController __result)
	{
		if (!MpSession.Active)
		{
			return true;
		}
		UIAdventureMapOverlayController adventureMapInstance = __instance._adventureMapInstance;
		if ((Object)(object)adventureMapInstance == null || !((Component)(object)adventureMapInstance).gameObject.activeInHierarchy)
		{
			return true;
		}
		__result = adventureMapInstance;
		Diagnostics.Count("map-double-open-blocked");
		MpLog.Info("the adventure map was asked to open while one was already up; kept the existing one");
		return false;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(MapManager), "ShowMap")]
	private static void HostMapShown(bool __runOriginal)
	{
		if (__runOriginal)
			MapSync.HostMapShown();
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(MapManager), "EnterNode")]
	private static void NodeEntered()
	{
		MapSync.NodeEntered();
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIAdventureMapOverlayController), "OnNodeChosen")]
	private static bool OnlyTheHostChooses(AdventureMapNode node)
	{
		if (MpSession.IsClient && MpSession.Connected && !MapSync.Replaying)
		{
			if (node != null && node.MapNode != null)
			{
				bool allowTrigger = Plugin.GuestCanTriggerDoors == null || Plugin.GuestCanTriggerDoors.Value;
				if (allowTrigger)
				{
					Point p = node.MapNode.point;
					SceneSync.GuestRequestScene(SceneSync.TriggerAdventureMapNode, "", p.x, new Vector3(p.x, p.y, 0f), pingOnly: false, ignoreMenus: true);
				}
				else
				{
					MapSync.GuestHighlighted(node);
				}
			}
			return false;
		}
		return true;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIAdventureMapOverlayController), "OnNodeChosen")]
	private static void HostChose(AdventureMapNode node)
	{
		MapSync.HostChose(node);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIAdventureMapOverlayController), "OnNodeSelected")]
	private static void GuestHighlighted(AdventureMapNode node)
	{
		MapSync.GuestHighlighted(node);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIAdventureMapOverlayController), "OnCancelButtonInput")]
	private static void HostCancelled(UIAdventureMapOverlayController __instance)
	{
		if (__instance._didCancel)
		{
			MapSync.HostCancelled();
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIMenuBase), "Hide")]
	private static void HostClosed(UIMenuBase __instance)
	{
		if (__instance is UIAdventureMapOverlayController)
		{
			MapSync.HostMapHidden();
		}
	}
}
