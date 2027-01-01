using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Spine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class CheckLinePatches
{
	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_BaseTeleporter), "HandleAnimationStateEvent")]
	private static void WarpInEvent(Event e)
	{
		if (MpSession.Connected && e != null && e.Data?.Name != null && e.Data.Name.StartsWith("warp-in"))
		{
			MpLog.Info($"warp-in {e.Data.Name}; silhouette overrides local {Diagnostics.Overrides(Slots.Local)} other {Diagnostics.Overrides(Slots.Remote)}");
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(PlayerRelic), "UseRelic")]
	private static void RelicUsed(PlayerRelic __instance, RelicType relicType)
	{
		if (MpSession.Connected && !(__instance == null))
		{
			string arg = (Slots.IsRemote(__instance.playerFarming) ? "other player's" : "local");
			MpLog.Info($"relic {relicType} used by the {arg} character");
		}
	}
}
