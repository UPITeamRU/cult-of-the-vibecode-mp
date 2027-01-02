using System;
using System.Collections;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using MMBiomeGeneration;
using MMRoomGeneration;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

// On the first floor the Goat's entry walk starts after a 0.25 s yield, outside
// PlacePlayer. Restrict the guard to each MoveNext call, never across a yield.
[HarmonyPatch(typeof(BiomeGenerator), "PlayersFirstEnterRoomDelayedGotoAndStop", MethodType.Enumerator)]
internal static class FirstEntryWalk
{
	internal static bool Running { get; private set; }

	[HarmonyPrefix]
	private static void Enter(out bool __state)
	{
		__state = Running;
		Running = MpSession.Connected;
	}

	[HarmonyFinalizer]
	private static void Leave(bool __state) => Running = __state;
}

[HarmonyPatch]
internal static class DungeonPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(BiomeGenerator), "GenerateRoutine")]
	private static bool SharedSeed(BiomeGenerator __instance, ref IEnumerator __result)
	{
		return DungeonSync.BeforeGenerate(__instance, ref __result);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(BiomeGenerator), "ChangeRoom", new Type[]
	{
		typeof(int),
		typeof(int)
	})]
	private static bool GuestFollowsRoomsByCoordinate(out (int x, int y) __state)
	{
		BiomeGenerator bg = BiomeGenerator.Instance;
		__state = (bg != null ? bg.CurrentX : 0, bg != null ? bg.CurrentY : 0);
		if (MpSession.IsClient)
		{
			return DungeonSync.ReplayingRoom;
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(BiomeGenerator), "ChangeRoom", new Type[] { typeof(Vector2Int) })]
	private static bool GuestFollowsRoomsByDirection(out (int x, int y) __state)
	{
		BiomeGenerator bg = BiomeGenerator.Instance;
		__state = (bg != null ? bg.CurrentX : 0, bg != null ? bg.CurrentY : 0);
		if (MpSession.IsClient)
		{
			return DungeonSync.ReplayingRoom;
		}
		return true;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(BiomeGenerator), "ChangeRoom", new Type[]
	{
		typeof(int),
		typeof(int)
	})]
	private static void HostChangedRoomByCoordinate((int x, int y) __state)
	{
		DungeonSync.HostRoomChanged(__state.x, __state.y);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(BiomeGenerator), "ChangeRoom", new Type[] { typeof(Vector2Int) })]
	private static void HostChangedRoomByDirection((int x, int y) __state)
	{
		DungeonSync.HostRoomChanged(__state.x, __state.y);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(BiomeGenerator), "PlacePlayer")]
	private static void BeforePlacePlayer(BiomeGenerator __instance)
	{
		DungeonSync.BeforePlacePlayer(__instance);
	}

	[HarmonyFinalizer]
	[HarmonyPatch(typeof(BiomeGenerator), "PlacePlayer")]
	private static Exception AfterPlacePlayer(BiomeGenerator __instance, Exception __exception)
	{
		DungeonSync.AfterPlacePlayer(__instance, __exception == null);
		return __exception;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(GenerateRoom), "Generate", new Type[]
	{
		typeof(int),
		typeof(GenerateRoom.ConnectionTypes),
		typeof(GenerateRoom.ConnectionTypes),
		typeof(GenerateRoom.ConnectionTypes),
		typeof(GenerateRoom.ConnectionTypes)
	})]
	private static void RoomSeedKnown(int Seed)
	{
		RoomRandom.RoomStarting(Seed);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnemyModifier), "GetModifier", new Type[] { typeof(float) })]
	private static bool GuestsDoNotRollModifiers(ref EnemyModifier __result)
	{
		if (!MpSession.IsClient)
		{
			return true;
		}
		__result = null;
		return false;
	}
}
