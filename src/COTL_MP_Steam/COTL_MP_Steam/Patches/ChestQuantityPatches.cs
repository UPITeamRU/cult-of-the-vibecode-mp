using System;
using System.Reflection;
using COTL_MP_Steam.Sync;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch(typeof(Interaction_Chest), "GiveRewardDelay", MethodType.Enumerator)]
[HarmonyPatch(new Type[] { typeof(float) })]
internal static class ChestQuantityPatches
{
	private static FieldInfo _owner;

	private static Interaction_Chest Chest(object routine)
	{
		if (_owner == null || _owner.DeclaringType != routine.GetType())
		{
			_owner = AccessTools.Field(routine.GetType(), "<>4__this");
		}
		return _owner?.GetValue(routine) as Interaction_Chest;
	}

	[HarmonyPrefix]
	private static void Before(object __instance, out object __state)
	{
		__state = SharedRewards.EnterPayoutStream(Chest(__instance));
	}

	[HarmonyFinalizer]
	private static void After(object __instance, bool __result, object __state, Exception __exception)
	{
		SharedRewards.ExitPayoutStream(Chest(__instance), __state, !__result || __exception != null);
	}
}
