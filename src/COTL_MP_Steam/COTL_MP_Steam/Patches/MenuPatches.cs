using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Lamb.UI;
using Lamb.UI.PauseMenu;
using src.UINavigator;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class MenuPatches
{
	internal static void PruneStaleMenus(bool clearForceBlock = false)
	{
		bool pruned = false;
		if (UIMenuBase.ActiveMenus != null && UIMenuBase.ActiveMenus.Count > 0)
		{
			for (int i = UIMenuBase.ActiveMenus.Count - 1; i >= 0; i--)
			{
				if (UIMenuBase.ActiveMenus[i] == null)
				{
					UIMenuBase.ActiveMenus.RemoveAt(i);
					pruned = true;
				}
			}
		}
		bool noActiveMenus = UIMenuBase.ActiveMenus == null || UIMenuBase.ActiveMenus.Count == 0;
		if (noActiveMenus && (pruned || clearForceBlock))
		{
			if (GameManager.InMenu)
			{
				GameManager.InMenu = false;
			}
			if (clearForceBlock && MonoSingleton<UIManager>.Instance != null && MonoSingleton<UIManager>.Instance.ForceBlockMenus)
			{
				MonoSingleton<UIManager>.Instance.ForceBlockMenus = false;
			}
		}
		if (pruned)
		{
			MpLog.Info("pruned destroyed menu entry from UIMenuBase.ActiveMenus");
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIMenuBase), "OnDestroy")]
	private static void RemoveDestroyedMenuFromActiveList(UIMenuBase __instance)
	{
		if (!MpSession.Active || UIMenuBase.ActiveMenus == null || UIMenuBase.ActiveMenus.Count == 0)
		{
			return;
		}
		bool removed = false;
		for (int i = UIMenuBase.ActiveMenus.Count - 1; i >= 0; i--)
		{
			UIMenuBase m = UIMenuBase.ActiveMenus[i];
			if (m == null || ReferenceEquals(m, __instance))
			{
				UIMenuBase.ActiveMenus.RemoveAt(i);
				removed = true;
			}
		}
		if (removed && UIMenuBase.ActiveMenus.Count == 0)
		{
			if (GameManager.InMenu)
			{
				GameManager.InMenu = false;
			}
			UINavigatorNew nav = MonoSingleton<UINavigatorNew>.Instance;
			if (nav != null)
			{
				nav.LockInput = false;
				nav.LockNavigation = false;
			}
			MpLog.Info($"removed destroyed {(__instance != null ? __instance.GetType().Name : "menu")} from ActiveMenus");
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIManager), "IsPaused", MethodType.Getter)]
	private static void WorldKeepsRunningOnline(ref bool __result)
	{
		if (MpSession.Active)
		{
			__result = false;
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIManager), "ShowPauseMenu")]
	private static void PauseMenuDoesNotPauseOnline(UIManager __instance)
	{
		ClearPaused(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIManager), "ShowDetailsMenu")]
	private static void DetailsMenuDoesNotPauseOnline(UIManager __instance)
	{
		ClearPaused(__instance);
	}

	private static void ClearPaused(UIManager manager)
	{
		if (MpSession.Active && manager != null)
		{
			manager.IsPaused = false;
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIPauseMenuController), "Update")]
	private static bool PauseMenuDoesNotZeroTimeOnline()
	{
		return !MpSession.Active;
	}
}
