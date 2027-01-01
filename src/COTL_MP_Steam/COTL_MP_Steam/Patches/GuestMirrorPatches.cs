using System;
using System.Collections.Generic;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class GuestMirrorPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(TimeManager), "Simulate")]
	private static void EnteredSimulation()
	{
		GuestMirror.EnterSimulation();
	}

	[HarmonyFinalizer]
	[HarmonyPatch(typeof(TimeManager), "Simulate")]
	private static void LeftSimulation()
	{
		GuestMirror.ExitSimulation();
	}

	/// <summary>
	/// BUG-04: Defensive guard against Structures_BuildSite.get_IsObstructed() NRE
	/// when FindPlacementRegion() or GetTileGridTile(GridTilePosition) is null
	/// (e.g., off-screen Base simulation during Dungeons or orphaned BuildSites).
	/// </summary>
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Structures_BuildSite), "IsObstructed", MethodType.Getter)]
	private static bool SafeBuildSiteIsObstructed(Structures_BuildSite __instance, ref bool __result)
	{
		if (__instance?.Data == null)
		{
			__result = false;
			return false;
		}
		Structures_PlacementRegion placementRegion = __instance.FindPlacementRegion();
		if (placementRegion == null || placementRegion.GetTileGridTile(__instance.Data.GridTilePosition) == null)
		{
			__result = false;
			return false;
		}
		return true;
	}

	/// <summary>
	/// BUG-04: Keep Guest's off-screen follower work task selection suppressed during TimeManager.Simulate
	/// so Guest never assigns local Base build/chop/harvest tasks while Host owns the simulation.
	/// </summary>
	[HarmonyPrefix]
	[HarmonyPatch(typeof(FollowerBrain), "GetDesiredTask_Work")]
	private static bool HostRunsBaseWorkTasks(ref List<FollowerTask> __result)
	{
		if (!GuestMirror.SkipInSimulation("worktask"))
		{
			return true;
		}
		__result = new List<FollowerTask>();
		return false;
	}

	/// <summary>
	/// BUG-13: Suppress Guest's local unseeded PlaceRubble generation so Guest does not invent
	/// divergent BERRY_BUSH/TREE/RUBBLE structures with conflicting StructureIDs on Base load.
	/// </summary>
	[HarmonyPrefix]
	[HarmonyPatch(typeof(StructureManager), "PlaceRubble", new Type[]
	{
		typeof(FollowerLocation),
		typeof(List<Structures_PlacementRegion>)
	})]
	private static bool HostPlacesRubble()
	{
		return !GuestMirror.Skip("rubble");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(StructureManager), "PlaceRubble", new Type[]
	{
		typeof(FollowerLocation),
		typeof(List<PlacementRegion.ResourcesAndCount>),
		typeof(Structures_PlacementRegion),
		typeof(PolygonCollider2D)
	})]
	private static bool HostPlacesRubbleDetailed()
	{
		return !GuestMirror.Skip("rubble");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(StructureManager), "PlaceRotRubble", new Type[]
	{
		typeof(FollowerLocation),
		typeof(List<Structures_PlacementRegion>)
	})]
	private static bool HostPlacesRotRubble()
	{
		return !GuestMirror.Skip("rotrubble");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(StructureManager), "PlaceRotRubble", new Type[]
	{
		typeof(FollowerLocation),
		typeof(PlacementRegion.TileGridTile),
		typeof(Structures_PlacementRegion),
		typeof(float)
	})]
	private static bool HostPlacesRotRubbleTile()
	{
		return !GuestMirror.Skip("rotrubble");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(StructureManager), "PlantSaplings", new Type[]
	{
		typeof(FollowerLocation),
		typeof(List<Structures_PlacementRegion>)
	})]
	private static bool HostPlantsSaplings()
	{
		return !GuestMirror.Skip("saplings");
	}

	// The base also calls the single-tile overload directly. WeedSync
	// recreates those visuals from the host without rolling any rubble.
	[HarmonyPrefix]
	[HarmonyPatch(typeof(StructureManager), "PlaceWeed", new Type[]
	{
		typeof(FollowerLocation), typeof(PlacementRegion.TileGridTile),
		typeof(Structures_PlacementRegion), typeof(int), typeof(int)
	})]
	private static bool HostPlacesWeedVisuals(FollowerLocation location)
	{
		return location != FollowerLocation.Base || !GuestMirror.BaseSimulationSuppressed;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(StructureManager), "CreateWeeds", new Type[]
	{
		typeof(FollowerLocation),
		typeof(List<Structures_PlacementRegion>),
		typeof(PolygonCollider2D),
		typeof(int)
	})]
	private static bool HostCreatesWeeds()
	{
		return !GuestMirror.Skip("createweeds");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FollowerBrain), "MakeSick")]
	private static bool HostRollsSickness()
	{
		return !GuestMirror.SkipInSimulation("sick");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FollowerBrain), "MakeStarve")]
	private static bool HostRollsStarving()
	{
		return !GuestMirror.SkipInSimulation("starve");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FollowerBrain), "MakeDissenter")]
	private static bool HostRollsDissent()
	{
		return !GuestMirror.SkipInSimulation("dissent");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FollowerBrain), "MakeFreezing")]
	private static bool HostRollsFreezing()
	{
		return !GuestMirror.SkipInSimulation("freeze");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(StructureBrain), "SnowedUnder")]
	private static bool HostSnowsStructuresUnder(ref bool __result)
	{
		if (StructureSync.Applying || !GuestMirror.Skip("snowed"))
		{
			return true;
		}
		__result = false;
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(StructureManager), "PlaceIceBlock", new Type[]
	{
		typeof(FollowerLocation),
		typeof(List<Structures_PlacementRegion>)
	})]
	private static bool HostPlacesIce()
	{
		return !GuestMirror.Skip("ice");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(StructureManager), "PlaceSnowDrift", new Type[]
	{
		typeof(FollowerLocation),
		typeof(List<Structures_PlacementRegion>)
	})]
	private static bool HostPlacesSnowDrifts()
	{
		return !GuestMirror.Skip("snowdrift");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(StructureManager), "UpdateWeeds")]
	private static bool HostGrowsWeeds()
	{
		return !GuestMirror.Skip("weeds");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(StructureBrain), "OnNewPhaseStarted")]
	private static bool HostCollapsesBurningStructures()
	{
		return !GuestMirror.Skip("burncollapse");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Structures_Bed), "OnNewDayStarted")]
	private static bool HostCollapsesBeds()
	{
		return !GuestMirror.Skip("bedcollapse");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Structures_FarmerPlot), "OnNewPhaseStarted")]
	private static bool HostGrowsCrops()
	{
		return !GuestMirror.Skip("crops");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FollowerBrain), "BeginReconsider")]
	private static bool HostPicksTasks(FollowerBrain __instance, ref bool __result)
	{
		if (!GuestMirror.SkipForMirrored(__instance, "reconsider", onlyInSimulation: false))
		{
			return true;
		}
		__instance.ShouldReconsiderTask = false;
		__result = false;
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FollowerBrain), "TransitionToTask")]
	private static bool HostTransitionsTasks(FollowerBrain __instance)
	{
		return !GuestMirror.SkipForMirrored(__instance, "transition", onlyInSimulation: true);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FollowerBrain), "HardSwapToTask")]
	private static bool HostSwapsTasks(FollowerBrain __instance, FollowerTask nextTask)
	{
		if (nextTask is FollowerTask_Imprisoned || __instance?.CurrentTask == null)
		{
			return true;
		}
		return !GuestMirror.SkipForMirrored(__instance, "swap", onlyInSimulation: true);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FollowerBrain), "Die")]
	private static bool HostDecidesDeaths(FollowerBrain __instance)
	{
		return !GuestMirror.SkipForMirrored(__instance, "die", onlyInSimulation: true);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FollowerBrain), "Leave")]
	private static bool HostDecidesLeaving(FollowerBrain __instance)
	{
		return !GuestMirror.SkipForMirrored(__instance, "leave", onlyInSimulation: true);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Follower), "Leave")]
	private static bool HostDecidesWalkingOut(Follower __instance)
	{
		return !GuestMirror.SkipForMirrored((__instance != null) ? __instance.Brain : null, "walkout", onlyInSimulation: true);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(SeasonsManager), "TriggerLightningStrike")]
	private static bool HostAimsLightning()
	{
		if (GuestMirror.GuestSkipsLightning())
		{
			return false;
		}
		GuestMirror.HostDecidingStrike(deciding: true);
		return true;
	}

	[HarmonyFinalizer]
	[HarmonyPatch(typeof(SeasonsManager), "TriggerLightningStrike")]
	private static void LightningAimed()
	{
		GuestMirror.HostDecidingStrike(deciding: false);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Follower), "LightningStrikeIncoming")]
	private static void StrikeAimedAtFollower(Follower __instance)
	{
		GuestMirror.HostStrikeOnFollower(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_LightningStructure), "Configure")]
	private static void StrikeAimedAtStructure(Structure structure)
	{
		GuestMirror.HostStrikeOnStructure(structure);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(WeatherSystemController), "TriggerLightningStrike", new Type[] { typeof(StructureBrain) })]
	private static void StrikeHitStructure(StructureBrain structure)
	{
		GuestMirror.HostStrikeOnBrain(structure);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(WeatherSystemController), "TriggerLightningStrike", new Type[] { })]
	private static void StrikeNearPlayer()
	{
		GuestMirror.HostStrikeNearPlayer();
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(WeatherSystemController), "ChooseWeather")]
	private static bool HostChoosesWeather()
	{
		return !GuestMirror.Skip("weather");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Onboarding), "Update")]
	private static bool HostPicksOnboardingQuests()
	{
		return !GuestMirror.Skip("onboardquest");
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(FollowerManager), "FollowerDie")]
	private static void FollowerDied(int ID)
	{
		GuestMirror.HostFollowerDied(ID);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(FollowerManager), "FollowerLeave")]
	private static void FollowerLeft(int ID)
	{
		GuestMirror.HostFollowerLeft(ID);
	}
}
