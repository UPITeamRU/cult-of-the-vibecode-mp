using System;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class TrapEffectPatches
{
	[HarmonyPostfix]
	[HarmonyPatch(typeof(TrapSpikesSpawnOthers), "OnEnable")]
	private static void Spikes(TrapSpikesSpawnOthers __instance)
	{
		EffectSync.LocalOwnedEffectAtFrameEnd(0, __instance.gameObject, 0f, 0f);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(TrapRockFall), "Drop")]
	private static void RockFall(TrapRockFall __instance, bool showDebris)
	{
		EffectSync.LocalOwnedEffectAtFrameEnd(1, __instance.gameObject, showDebris ? 1f : 0f, 0f);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(TrapLava), "CreateLava", new Type[]
	{
		typeof(GameObject),
		typeof(Vector3),
		typeof(Transform),
		typeof(Health)
	})]
	private static void Lava(GameObject prefab, Vector3 position)
	{
		EffectSync.LocalOwnedEffect(2, prefab, position, 0f, 0f);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(TrapLava), "CreateLava", new Type[]
	{
		typeof(GameObject),
		typeof(Vector3),
		typeof(Transform),
		typeof(Health),
		typeof(float)
	})]
	private static void LavaTimed(GameObject prefab, Vector3 position, float lifetime)
	{
		EffectSync.LocalOwnedEffect(2, prefab, position, lifetime, 0f);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Explosion), "CreateExplosion")]
	private static void Blast(Vector3 position, Health.Team team, float Size, bool noDistort, GameObject __result)
	{
		EffectSync.GuestNeutersExplosion(__result, team);
		if (team == Health.Team.Team2)
		{
			if (BombTargets.Claims(position))
			{
				Diagnostics.Count("blast-frombomb");
			}
			else if (MpSession.IsHost && MpSession.Connected)
			{
				EffectSync.LocalEffect(3, string.Empty, position, 0f, 1f, Size, noDistort ? 1f : 0f);
			}
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(LightningRingExplosion), "CreateExplosion")]
	private static void RingBlast(Vector3 position, Health.Team team, float expansionSpeed, float maxRadiusTarget, GameObject __result)
	{
		EffectSync.GuestNeutersExplosion(__result, team);
		if (team == Health.Team.Team2 && MpSession.IsHost && MpSession.Connected)
		{
			EffectSync.LocalEffect(4, string.Empty, position, 0f, 1f, expansionSpeed, maxRadiusTarget);
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(ArrowLightningBeam), "CreateBeam", new Type[]
	{
		typeof(string),
		typeof(bool),
		typeof(Vector3[]),
		typeof(float),
		typeof(float),
		typeof(Health.Team),
		typeof(Transform),
		typeof(bool),
		typeof(bool),
		typeof(Action<ArrowLightningBeam>),
		typeof(float),
		typeof(float),
		typeof(Health),
		typeof(Health.AttackFlags)
	})]
	private static void Beam(string path, bool simplifiedPolygon, Vector3[] positions, float width, float duration, Health.Team team, float signpostDuration, float signpostWidth)
	{
		EffectSync.LocalBeam(positions, simplifiedPolygon, width, duration, team, signpostDuration, signpostWidth, path?.Contains("Fire") ?? false);
	}
}
