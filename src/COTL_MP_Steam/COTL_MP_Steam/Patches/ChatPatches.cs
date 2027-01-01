using COTL_MP_Steam.UI;
using HarmonyLib;
using Lamb.UI;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class ChatPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIManager), "ShowPauseMenu")]
	private static bool NoPauseWhileTyping()
	{
		if (!ChatBox.BlocksPauseMenu)
		{
			return !MultiplayerHub.BlocksPauseMenu;
		}
		return false;
	}
}
