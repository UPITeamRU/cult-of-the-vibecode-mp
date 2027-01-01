using System;
using System.Collections;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using MMRoomGeneration;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch(typeof(GenerateRoom), "Generate", MethodType.Enumerator)]
[HarmonyPatch(new Type[] { })]
internal static class RoomRandomPatches
{
	[HarmonyPrefix]
	private static void Before(object __instance)
	{
		RoomRandom.Enter(__instance);
	}

	[HarmonyPostfix]
	private static void After(object __instance, bool __result)
	{
		RoomRandom.Exit(__instance);
		if (!__result)
		{
			RoomRandom.Finished(__instance);
		}
	}
}

/// <summary>
/// Makes GenerateRoom.DisableIslands run IslandPiece.InitIsland sequentially in multiplayer
/// so Host and Guest consume RandomSeed and BiomeGenerator.UsedEncounters in the exact same order
/// regardless of async Addressables load latency.
/// </summary>
[HarmonyPatch(typeof(GenerateRoom), "DisableIslands")]
internal static class RoomIslandDeterministicPatches
{
	[HarmonyPrefix]
	private static bool SequentialInMp(GenerateRoom __instance, ref IEnumerator __result)
	{
		if (!MpSession.Active || __instance == null || __instance.Pieces == null || __instance.DecorationList == null)
		{
			return true;
		}
		__result = RunSequentially(__instance);
		return false;
	}

	private static IEnumerator RunSequentially(GenerateRoom room)
	{
		foreach (IslandPiece piece in room.Pieces)
		{
			if (piece == null)
			{
				continue;
			}
			bool done = false;
			yield return room.StartCoroutine(piece.InitIsland(room.RandomSeed, room.DecorationList.SpriteShapeSecondary, () => done = true));
			while (!done)
			{
				yield return null;
			}
		}
	}
}
