using System;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class SimpleConversationPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_SimpleConversation), "OnInteract", new Type[] { typeof(StateMachine) })]
	private static void Interacted(Interaction_SimpleConversation __instance)
	{
		if (!(__instance != null) || !__instance.Spoken)
		{
			Share(__instance);
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_SimpleConversation), "Play", new Type[] { typeof(GameObject) })]
	private static void Played(Interaction_SimpleConversation __instance, ref GameObject player)
	{
		if (MpSession.IsClient && MpSession.Connected && Slots.Local != null && (player == null || Slots.IsRemoteGameObject(player)))
		{
			player = Slots.Local.gameObject;
		}
		Share(__instance);
	}

	private static void Share(Interaction_SimpleConversation instance)
	{
		if (!(instance == null) && (!(instance.Spine == null) || !(instance.StorySpine == null)) && MpSession.IsHost && Features.On(Feature.Conversations))
		{
			CutsceneSync.OpenShared("Interaction_SimpleConversation");
		}
	}
}
