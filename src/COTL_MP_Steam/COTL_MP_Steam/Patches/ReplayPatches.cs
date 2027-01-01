using System;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Lamb.UI;
using MMTools;
using src.UI.Overlays.TutorialOverlay;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class ReplayPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(MMTransition), "Play")]
	private static void RoomSwitchCheckpoint(ref Action CallBack)
	{
		Checkpoints.WrapTransition(ref CallBack);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Ritual), "FollowersInPosition")]
	private static void RitualFollowersPlaced(ref bool __result)
	{
		Checkpoints.FollowersChecked(ref __result);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_TempleAltar), "FollowersInPosition")]
	private static void SermonFollowersPlaced(ref bool __result)
	{
		Checkpoints.FollowersChecked(ref __result);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(RitualFirePit), "FollowersInPosition", new Type[] { typeof(int) })]
	private static void FirePitFollowersPlaced(ref bool __result)
	{
		Checkpoints.FollowersChecked(ref __result);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(RitualFeast), "FollowersInPosition")]
	private static void FeastFollowersPlaced(ref bool __result)
	{
		Checkpoints.FollowersChecked(ref __result);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Ritual), "RemoveProblematicFollowers")]
	private static bool HostDropsProblemFollowers()
	{
		return !(COTL_MP_Steam.Session.MpSession.IsClient && COTL_MP_Steam.Session.MpSession.Connected) && !Checkpoints.Replayer;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(SimulationManager), "Pause")]
	private static bool HostPauses()
	{
		return SimPauseSync.Allow();
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(SimulationManager), "UnPause")]
	private static bool HostResumes()
	{
		return SimPauseSync.Allow();
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(SinOnboardingMenu), "SinIntroSequenceIE")]
	private static void SinOnboardingStarted()
	{
		RoutineReplay.HostStarted("SinOnboarding");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(DoctrineController), "Play")]
	private static bool HostDeclaresDoctrines()
	{
		return !RoutineReplay.SkipsDoctrine;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UITutorialOverlayController), "Show", new Type[]
	{
		typeof(TutorialTopic),
		typeof(float),
		typeof(bool)
	})]
	private static void TutorialShown(UITutorialOverlayController __instance, TutorialTopic topic)
	{
		TutorialSync.LocalShown(topic, __instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIManager), "ShowUpgradeTree")]
	private static void UpgradeTreeShown(UIUpgradeTreeMenuController __result)
	{
		TutorialSync.TreeShown(__result);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(DataManager), "TryRevealTutorialTopic")]
	private static bool HostRevealsTutorials(ref bool __result)
	{
		if (!TutorialSync.ClientSkipsReveal())
		{
			return true;
		}
		__result = false;
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_TempleAltar), "DoRitual")]
	private static bool HostRunsTheRitual()
	{
		return !RoutineReplay.SkipRitual();
	}
}
