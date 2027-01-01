using System;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using MMBiomeGeneration;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class MainPlayerPatches
{
	private const float LogEverySeconds = 10f;

	private static float _nextLog;

	private static bool BypassForPlacement =>
		!SyncMutants.UsePreviousRoomGuestSpawn &&
		(DungeonSync.InPlacePlayer || BaseRoomSync.InPositionPlayer);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerFarming), "SetMainPlayer", new Type[] { typeof(PlayerFarming) })]
	private static bool TheOtherPlayerIsNeverMain(PlayerFarming playerFarming)
	{
		if (!MpSession.Connected || RitualSync.Active || BypassForPlacement || playerFarming == null || !Slots.IsRemote(playerFarming))
		{
			return true;
		}
		Diagnostics.Count("mainplayer-kept");
		if (Time.unscaledTime >= _nextLog)
		{
			_nextLog = Time.unscaledTime + 10f;
			MpLog.Info("kept the local character as the main player; the game tried to hand it to the other player's character");
		}
		return false;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(PlayerFarming), "ResetMainPlayer")]
	private static void LocalStaysMain()
	{
		if (MpSession.Connected && !RitualSync.Active && !BypassForPlacement)
		{
			PlayerFarming local = Slots.Local;
			if (!(local == null) && !(PlayerFarming.Instance == local))
			{
				PlayerFarming.Instance = local;
				Diagnostics.Count("mainplayer-reset-kept");
			}
		}
	}

	/// <summary>
	/// Guards BUG-01 across ALL branches of BiomeGenerator.PlacePlayer() (including Branch C for
	/// already-completed rooms, which omits ResetMainPlayer() before PositionAllPlayers): ensures
	/// the placement anchor passed to PositionAllPlayers is always the newly placed room door
	/// anchor on BiomeGenerator.Instance.Player, never the Guest's previous-room coordinates.
	/// </summary>
	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerFarming), "PositionAllPlayers", new Type[] { typeof(Vector3), typeof(bool) })]
	private static void AnchorPlacementOnDoor(ref Vector3 pos)
	{
		if (!MpSession.Connected || !MpSession.IsClient || SyncMutants.UsePreviousRoomGuestSpawn)
		{
			return;
		}
		if (DungeonSync.InPlacePlayer && BiomeGenerator.Instance != null && BiomeGenerator.Instance.Player != null)
		{
			pos = BiomeGenerator.Instance.Player.transform.position;
		}
	}
}
