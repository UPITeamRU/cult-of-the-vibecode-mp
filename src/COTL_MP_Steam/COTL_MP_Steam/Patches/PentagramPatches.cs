using System.Collections;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Lamb.UI;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class PentagramPatches
{
	private static readonly PentagramReturn Return = new();
	private static Interaction_BaseTeleporter _portal;
	private static PlayerFarming _player;
	private static UIWorldMapMenuController _map;

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_BaseTeleporter), "OnInteract")]
	private static void Entered(Interaction_BaseTeleporter __instance, StateMachine state, bool ___Used)
	{
		if (!MpSession.Connected || !___Used || state == null || Slots.Local?.state != state) return;
		_portal = __instance;
		_player = Slots.Local;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIWorldMapMenuController), "OnShowStarted")]
	private static void Opened(UIWorldMapMenuController __instance)
	{
		if (!MpSession.Connected || _portal == null || _player == null ||
			_portal.playerFarming != _player || _player != Slots.Local) return;
		_map = __instance;
		Return.Open(MpSession.RoomEpoch);
	}

	// A normal cancel calls TeleportIn from OnHideCompleted. Only a close without
	// that callback needs recovery. Scene changes and disconnects own their cleanup.
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_BaseTeleporter), "TeleportIn")]
	private static void Returning(Interaction_BaseTeleporter __instance)
	{
		if (__instance == _portal) Reset();
	}

	internal static void Reset()
	{
		Return.Clear();
		_portal = null;
		_player = null;
		_map = null;
	}

	internal static void RequestedTravel() => Return.RequestTravel(Time.realtimeSinceStartup);

	internal static void Tick()
	{
		if (!Return.Active) return;
		if (!MpSession.Connected || _portal == null || !_portal.isActiveAndEnabled ||
			_player == null || _player != Slots.Local || _player.state == null ||
			PlayerFarming.Location != FollowerLocation.Base)
		{
			Reset();
			return;
		}
		bool mapOpen = _map != null && _map.gameObject.activeInHierarchy;
		bool travelling = SceneSync.HasPending || MMTransition.IsPlaying || SaveHandoff.Receiving || BaseRoomSync.Placing;
		bool blocked = MMConversation.isPlaying || RitualSync.Active || _player.GoToAndStopping ||
			UIMenuBase.ActiveMenus.Count > 0 || _player.IsKnockedOut;
		if (!Return.TryReturn(MpSession.RoomEpoch, Time.realtimeSinceStartup, mapOpen, travelling, blocked))
		{
			if (!Return.Active) Reset();
			return;
		}
		var state = _player.state.CURRENT_STATE;
		var portal = _portal;
		Reset();
		if (state != StateMachine.State.CustomAnimation && state != StateMachine.State.InActive) return;
		MpLog.Info("world map closed without travel or cancel, returning through the pentagram");
		portal.TeleportIn();
	}

	// Vanilla waits for index zero and starts all other players concurrently.
	// During a map return, run just the local player's animation in the awaited
	// slot. Remote characters must remain visible where their owners left them.
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_BaseTeleporter), "SpawnPlayerIE")]
	private static bool LocalReturn(ref PlayerFarming playerFarming, ref Vector3 positionOffset,
		bool ___Used, ref IEnumerator __result)
	{
		if (!MpSession.Connected || !___Used || Slots.Local == null) return true;
		if (playerFarming != PlayerFarming.players[0])
		{
			__result = Empty();
			return false;
		}
		playerFarming = Slots.Local;
		if (MpSession.IsClient) positionOffset = Vector3.right * 0.5f;
		return true;
	}

	private static IEnumerator Empty() { yield break; }

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_BaseTeleporter), "HandleAnimationStateEvent")]
	private static void EnsureStencils(Interaction_BaseTeleporter __instance)
	{
		var stencils = __instance.PlayerStencilRT;
		if (!MpSession.Active || stencils == null || stencils.Length == 0 ||
			stencils.Length >= PlayerFarming.players.Count) return;
		System.Array.Resize(ref __instance.PlayerStencilRT, PlayerFarming.players.Count);
		for (int i = stencils.Length; i < __instance.PlayerStencilRT.Length; i++)
			__instance.PlayerStencilRT[i] = stencils[stencils.Length - 1];
	}
}
