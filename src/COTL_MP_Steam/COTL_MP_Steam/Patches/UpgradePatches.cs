using System.Collections;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Lamb.UI;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class UpgradePatches
{
	private static float _nextNotice;

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIUpgradeTreeMenuBase<UIUpgradeUnlockOverlayController>), "OnShowCompleted")]
	private static void EnterTreeReveal() => CultSync.InTreeReveal = true;

	[HarmonyFinalizer]
	[HarmonyPatch(typeof(UIUpgradeTreeMenuBase<UIUpgradeUnlockOverlayController>), "OnShowCompleted")]
	private static void ExitTreeReveal() => CultSync.InTreeReveal = false;

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIUpgradeTreeMenuBase<UIPlayerUpgradeUnlockOverlayController>), "OnShowCompleted")]
	private static void EnterPlayerTreeReveal() => CultSync.InTreeReveal = true;

	[HarmonyFinalizer]
	[HarmonyPatch(typeof(UIUpgradeTreeMenuBase<UIPlayerUpgradeUnlockOverlayController>), "OnShowCompleted")]
	private static void ExitPlayerTreeReveal() => CultSync.InTreeReveal = false;

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIUpgradePlayerTreeMenuController), "DoUnlock")]
	private static void GuestPlayerTreeUnlockPrefix(UpgradeSystem.Type upgrade)
	{
		if (MpSession.IsClient && MpSession.Connected)
		{
			CultSync.RequestPlayerTreeUpgrade(upgrade);
			CultSync.InTreeReveal = true;
		}
	}

	[HarmonyFinalizer]
	[HarmonyPatch(typeof(UIUpgradePlayerTreeMenuController), "DoUnlock")]
	private static void GuestPlayerTreeUnlockFinalizer()
	{
		if (MpSession.IsClient && MpSession.Connected)
		{
			CultSync.InTreeReveal = false;
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIUpgradeTreeMenuBase<UIUpgradeUnlockOverlayController>), "PerformUnlock")]
	private static bool RequestTreeUnlock(object __instance, UpgradeTreeNode node)
	{
		if (!MpSession.Connected || CultSync.PlayingUnlock || !(__instance is UIUpgradeTreeMenuController menu)) return true;
		if (!MpSession.IsClient) return true;
		CultSync.Buy(menu, node);
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIUpgradeTreeMenuController), "DoUnlock")]
	private static bool SpendOnlyOnce(UpgradeSystem.Type upgrade)
	{
		if (!MpSession.Connected) return true;
		if (MpSession.IsClient) return false; // Host already unlocked & decremented AbilityPoints atomically!
		return UpgradeSystem.AbilityPoints > 0 && !UpgradeSystem.GetUnlocked(upgrade);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_DoctrineStone), "Collect")]
	private static bool OnePickup(Interaction_DoctrineStone __instance) => CultSync.CollectStone(__instance);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(HUDDoctrineStoneCount), "Fly")]
	private static void EnsureStoneBeforeFly()
	{
		CultSync.EnsureDoctrineStone(PlayerFarming.Instance);
		CultSync.EnsureDoctrineStone(Slots.Local);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(DoctrineController), "Play")]
	private static void EnsureStoneBeforeDoctrinePlay()
	{
		CultSync.EnsureDoctrineStone(PlayerFarming.Instance);
		CultSync.EnsureDoctrineStone(Slots.Local);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(DoctrineController), "PlayCrystalDoctrine")]
	private static void EnsureStoneBeforeCrystalPlay()
	{
		CultSync.EnsureDoctrineStone(PlayerFarming.Instance);
		CultSync.EnsureDoctrineStone(Slots.Local);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_TempleAltar), "AskQuestionRoutine")]
	private static bool GuestSharedDoctrineCommit(Interaction_TempleAltar __instance, InventoryItem.ITEM_TYPE currency, ref IEnumerator __result)
	{
		if (!MpSession.IsClient || !MpSession.Connected || __instance == null)
		{
			return true;
		}
		__result = CultSync.GuestAskQuestionRoutine(__instance, currency);
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerDoctrineStone), "CompletedDoctrineStones", MethodType.Setter)]
	private static bool PreventDoubleStoneDecrement(int value)
	{
		if (MpSession.IsClient && MpSession.Connected && CultSync.SkipNextStoneDecrement && DataManager.Instance != null && value < DataManager.Instance.CompletedDoctrineStones)
		{
			CultSync.SkipNextStoneDecrement = false;
			return false;
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(BuildingShrine), "Update")]
	private static void BeforeDevotion(BuildingShrine __instance, out int __state)
	{
		__state = MpSession.IsClient && MpSession.Connected && __instance.Activating &&
			__instance.playerFarming == Slots.Local && __instance.StructureBrain != null
			? __instance.StructureBrain.SoulCount : -1;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(BuildingShrine), "Update")]
	private static void AfterDevotion(BuildingShrine __instance, int __state)
	{
		if (__state > 0 && __instance.StructureBrain != null)
			CultSync.ClaimDevotion(__instance, __state - __instance.StructureBrain.SoulCount);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(BuildingShrine), "GivePlayerSoul")]
	private static bool HostAwardsDevotion() => !MpSession.IsClient || !MpSession.Connected;

	[HarmonyPrefix]
	[HarmonyPatch(typeof(BuildingShrine), "GiveGodTearIE")]
	private static bool GuestRequestsGodTear(BuildingShrine __instance, ref IEnumerator __result)
	{
		if (!MpSession.IsClient || !MpSession.Connected) return true;
		CultSync.RequestGodTear(__instance);
		__result = EmptyRoutine();
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(BuildingShrinePassive), "Update")]
	private static void BeforePassiveDevotion(BuildingShrinePassive __instance, out int __state)
	{
		__state = MpSession.IsClient && MpSession.Connected && __instance.Activating &&
			__instance.playerFarming == Slots.Local && __instance.StructureBrain != null
			? __instance.StructureBrain.SoulCount : -1;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(BuildingShrinePassive), "Update")]
	private static void AfterPassiveDevotion(BuildingShrinePassive __instance, int __state)
	{
		if (__state > 0 && __instance.StructureBrain != null)
			CultSync.ClaimDevotion(__instance, __state - __instance.StructureBrain.SoulCount);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(BuildingShrinePassive), "GivePlayerSoul")]
	private static bool HostAwardsPassiveDevotion() => !MpSession.IsClient || !MpSession.Connected;

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_DiscipleCollectionShrine), "Update")]
	private static void BeforeDiscipleDevotion(Interaction_DiscipleCollectionShrine __instance, out int __state)
	{
		__state = MpSession.IsClient && MpSession.Connected && __instance.Activating &&
			__instance.playerFarming == Slots.Local && __instance.StructureBrain != null
			? __instance.StructureBrain.SoulCount : -1;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_DiscipleCollectionShrine), "Update")]
	private static void AfterDiscipleDevotion(Interaction_DiscipleCollectionShrine __instance, int __state)
	{
		if (__state > 0 && __instance.StructureBrain != null)
			CultSync.ClaimDevotion(__instance, __state - __instance.StructureBrain.SoulCount);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_RatauShrine), "Update")]
	private static void BeforeRatauDevotion(Interaction_RatauShrine __instance, out int __state)
	{
		__state = MpSession.IsClient && MpSession.Connected && __instance.Activating &&
			__instance.playerFarming == Slots.Local && __instance.StructureBrain != null
			? __instance.StructureBrain.SoulCount : -1;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_RatauShrine), "Update")]
	private static void AfterRatauDevotion(Interaction_RatauShrine __instance, int __state)
	{
		if (__state > 0 && __instance.StructureBrain != null)
			CultSync.ClaimDevotion(__instance, __state - __instance.StructureBrain.SoulCount);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerFarming), "GetXP")]
	private static bool HostOwnsCultXp()
	{
		if (!MpSession.IsClient || !MpSession.Connected || CultSync.ApplyingXp)
		{
			return true;
		}
		return false;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(PlayerFarming), "GetBlackSoul")]
	private static void ForwardFervourBlackSoulXp(PlayerFarming __instance, int delta, bool giveXp)
	{
		if (MpSession.IsClient && MpSession.Connected && giveXp && delta > 0 && __instance == Slots.Local)
		{
			CultSync.ForwardDevotionXp(delta);
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIPlayerUpgradesMenuController), "UpgradeItemSelected")]
	private static bool GuestCrownAbilityCommit(CrownAbilityItemBuyable upgradeItem)
	{
		if (!MpSession.IsClient || !MpSession.Connected || upgradeItem == null)
		{
			return true;
		}
		if (UpgradeSystem.GetUnlocked(upgradeItem.Type))
		{
			return true;
		}
		var cost = upgradeItem.Cost;
		int costType = cost != null ? (int)cost.CostItem : 0;
		int costValue = cost != null ? cost.CostValue : 0;
		if (costValue > 0 && Inventory.GetItemQuantity(costType) < costValue)
		{
			return true; // let vanilla shake/play cantAfford
		}
		CultSync.RequestCrownAbility(upgradeItem.Type, costType, costValue);
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIPlayerUpgradesMenuController), "FleeceItemSelected")]
	private static bool GuestFleeceCommit(int fleece)
	{
		if (!MpSession.IsClient || !MpSession.Connected || DataManager.Instance == null)
		{
			return true;
		}
		if (DataManager.Instance.UnlockedFleeces.Contains(fleece))
		{
			return true; // equip already-unlocked fleece locally
		}
		if (Inventory.GetItemQuantity(InventoryItem.ITEM_TYPE.TALISMAN) < 1)
		{
			return true; // let vanilla play cantAfford
		}
		CultSync.RequestFleece(fleece, (int)InventoryItem.ITEM_TYPE.TALISMAN, 1);
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UpgradeSystem), "UnlockAbility")]
	private static bool OnlyTheHostSpendsInspiration(UpgradeSystem.Type Type, ref bool __result)
	{
		if (!MpSession.IsClient || !MpSession.Connected || CultSync.ApplyingUpgrade || CultSync.ApplyingDoctrine || CultSync.InTreeReveal)
		{
			return true;
		}
		if (UpgradeSystem.GetUnlocked(Type))
		{
			return true;
		}
		// These two free unlocks are issued by the scripted relic tutorial.
		if (RelicRoomManager.Instance != null && DataManager.Instance.OnboardedRelics &&
			(Type == UpgradeSystem.Type.Relic_Pack_Default || Type == UpgradeSystem.Type.Relic_Pack_Coop))
			return true;
		if (Time.unscaledTime >= _nextNotice)
		{
			_nextNotice = Time.unscaledTime + 3f;
			MpSession.Say(MpSession.PeerName + " spends the cult's divine inspiration");
		}
		MpLog.Info($"refused a divine inspiration unlock for {Type}; the host owns the cult's upgrades");
		__result = false;
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(DoctrineUpgradeSystem), "UnlockAbility")]
	private static bool OnlyTheHostPicksDoctrines(DoctrineUpgradeSystem.DoctrineType Type, ref bool __result)
	{
		if (!MpSession.IsClient || !MpSession.Connected || CultSync.ApplyingDoctrine)
		{
			return true;
		}
		if (DoctrineUpgradeSystem.GetUnlocked(Type))
		{
			return true;
		}
		if (Time.unscaledTime >= _nextNotice)
		{
			_nextNotice = Time.unscaledTime + 3f;
			MpSession.Say(MpSession.PeerName + " picks the cult's doctrines");
		}
		MpLog.Info($"refused a doctrine unlock for {Type}; the host owns the cult's doctrines");
		__result = false;
		return false;
	}

	private static IEnumerator EmptyRoutine()
	{
		yield break;
	}
}
