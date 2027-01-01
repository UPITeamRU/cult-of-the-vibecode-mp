using System;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class BombPatches
{
	[HarmonyPostfix]
	[HarmonyPatch(typeof(MortarBomb), "Play")]
	private static void Mortar(MortarBomb __instance, Vector3 Position, float moveDuration, Health.Team bombTeam)
	{
		BombTargets.Remember(Position);
		EffectSync.LocalBomb(0, __instance, bombTeam, Position, moveDuration, 0f, 0f, 0f);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(KnockableMortarBomb), "Play", new Type[]
	{
		typeof(Vector3),
		typeof(float),
		typeof(Health),
		typeof(bool)
	})]
	private static void Knockable(KnockableMortarBomb __instance, Vector3 Position, float moveDuration, Health owner)
	{
		BombTargets.Remember(Position);
		EffectSync.LocalBomb(1, __instance, TeamOf(owner), Position, moveDuration, 0f, 0f, 0f);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(KnockableMortarBomb), "Play", new Type[]
	{
		typeof(Vector3),
		typeof(float),
		typeof(float),
		typeof(Health),
		typeof(bool)
	})]
	private static void KnockableTimed(KnockableMortarBomb __instance, Vector3 Position, float moveDuration, float explodeTimer, Health owner)
	{
		BombTargets.Remember(Position);
		EffectSync.LocalBomb(2, __instance, TeamOf(owner), Position, moveDuration, explodeTimer, 0f, 0f);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(GrenadeBullet), "Play")]
	private static void Grenade(GrenadeBullet __instance, float StartingHeight, float Angle, float Speed, float Grav, Health.Team team)
	{
		EffectSync.LocalBomb(3, __instance, team, Vector3.zero, StartingHeight, Angle, Speed, Grav);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(EnemyBomb), "Play")]
	private static void Bomb(EnemyBomb __instance, Vector3 Position, float moveDuration, Health.Team team)
	{
		BombTargets.Remember(Position);
		EffectSync.LocalBomb(4, __instance, team, Position, moveDuration, 0f, 0f, 0f);
	}

	private static Health.Team TeamOf(Health owner)
	{
		if (!(owner != null))
		{
			return Health.Team.Team2;
		}
		return owner.team;
	}
}
