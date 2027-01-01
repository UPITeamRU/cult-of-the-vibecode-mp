using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class ChestPayoutPatches
{
	private static bool Prepare()
	{
		return SharedRewards.RevealClosure() != null;
	}

	private static MethodBase TargetMethod()
	{
		return SharedRewards.RevealClosure();
	}

	private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
	{
		MethodInfo value = AccessTools.PropertyGetter(typeof(Random), "value");
		MethodInfo roll = AccessTools.Method(typeof(SharedRewards), "RelicRoll");
		foreach (CodeInstruction instruction in instructions)
		{
			if (instruction.Calls(value))
			{
				instruction.operand = roll;
			}
			yield return instruction;
		}
	}

	private static void Prefix(Interaction_Chest __instance)
	{
		SharedRewards.BeforePayout(__instance);
	}

	private static void Postfix(Interaction_Chest __instance)
	{
		SharedRewards.AfterPayout(__instance);
	}
}
