using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class RoomPatches
{
	[HarmonyPostfix]
	[HarmonyPatch(typeof(RoomLockController), "RoomCompleted")]
	private static void HostRoomCompleted(bool wasCombatRoom, bool doorsDown)
	{
		DungeonSync.HostRoomCompleted(wasCombatRoom, doorsDown);
	}

	/// <summary>
	/// Prevents delayed Guest arrival from re-sealing doors in a room the Host already completed with doors open (BUG-17).
	/// </summary>
	[HarmonyPrefix]
	[HarmonyPatch(typeof(RoomLockController), "CloseAll")]
	private static bool DoNotResealCompletedRoom()
	{
		if (MpSession.IsClient && MpSession.Connected && DungeonSync.IsCurrentRoomDoorsOpenCompleted())
		{
			MpLog.Info("skipped RoomLockController.CloseAll because host already completed this room");
			return false;
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(RoomLockController), "DoorUp")]
	private static bool DoNotResealCompletedDoor(RoomLockController __instance)
	{
		if (MpSession.IsClient && MpSession.Connected && __instance != null && !__instance.Standalone && DungeonSync.IsCurrentRoomDoorsOpenCompleted())
		{
			return false;
		}
		return true;
	}
}
