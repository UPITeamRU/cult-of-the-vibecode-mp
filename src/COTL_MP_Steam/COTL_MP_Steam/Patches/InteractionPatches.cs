using System;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Lamb.UI;
using Lamb.UI.KitchenMenu;
using Lamb.UI.RanchSelect;
using Lamb.UI.RefineryMenu;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class InteractionPatches
{
	private static int _depth;

	private static int _frame = -1;

	private static IEnumerable<MethodBase> TargetMethods()
	{
		Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
		foreach (Assembly assembly in assemblies)
		{
			Type[] types;
			try
			{
				types = assembly.GetTypes();
			}
			catch (ReflectionTypeLoadException ex)
			{
				types = ex.Types;
			}
			catch
			{
				continue;
			}
			Type[] array = types;
			foreach (Type type in array)
			{
				if (!(type == null) && typeof(Interaction).IsAssignableFrom(type))
				{
					MethodInfo method = type.GetMethod("OnInteract", BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new Type[1] { typeof(StateMachine) }, null);
					if (method != null && !method.IsAbstract)
					{
						yield return method;
					}
				}
			}
		}
	}

	[HarmonyPrefix]
	private static bool BeforeInteract(Interaction __instance, StateMachine state)
	{
		// BUG-13: Guard destroyed/null interaction components (e.g., tree chopped remotely mid-interact)
		if (__instance == null || !__instance || __instance.gameObject == null)
		{
			return false;
		}
		if (_frame != Time.frameCount)
		{
			_frame = Time.frameCount;
			_depth = 0;
		}
		if (_depth++ > 0)
		{
			return true;
		}
		InteractSync.LocalInteractionStarted(state);
		ConversationSync.BeforeInteract();
		if (!InteractSync.Replaying && !ConversationSync.Replaying && InteractLock.BlockedByPeer(__instance))
		{
			return false;
		}
		if (!InteractSync.GuestBeforeInteract(__instance, state))
		{
			return false;
		}
		if (!ObjectiveSync.GuestBeforeInteract(__instance, state))
		{
			return false;
		}
		if (!SharedRewards.BeforeInteract(__instance, state))
		{
			return false;
		}
		HealthSync.MarkLocalBaseline();
		return true;
	}

	[HarmonyPostfix]
	private static void GuestInteracted(Interaction __instance, StateMachine state, bool __runOriginal)
	{
		if (--_depth > 0)
		{
			return;
		}
		_depth = 0;
		InteractSync.LocalInteractionEnded();
		SharedRewards.AfterInteract(__runOriginal);
		if (__runOriginal)
		{
			if (InteractSync.IsRelayed(__instance))
			{
				HealthSync.AbsorbLocalChange();
			}
			if (!InteractSync.Replaying && !ConversationSync.Replaying)
			{
				InteractLock.LocalStarted(__instance, state);
			}
			InteractSync.GuestInteracted(__instance, state);
			InteractSync.HostInteracted(__instance, state);
			ConversationSync.AfterInteract(__instance, state);
		}
	}
}

/// <summary>
/// BUG-09 &amp; BUG-13: Defensive EndIndicateHighlightedUpdate guard + Guest-side Host-Proxy commit hooks
/// so Guest can open all Tier A base buildings, FarmPlot pickers, and Tier A shops smoothly while
/// Host authoritatively validates &amp; commits the state mutations with zero menus popped on Host.
/// </summary>
[HarmonyPatch]
internal static class GuestActionCommitPatches
{
	private static bool IsGuestCommit => MpSession.IsClient && MpSession.Connected && !InteractSync.Replaying && InteractSync.GuestMenusAllowed;

	// BUG-13: Guard EndIndicateHighlightedUpdate against destroyed Component NRE (Woodcutting NRE)
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction), "EndIndicateHighlightedUpdate")]
	private static bool SafeEndIndicateHighlightedUpdate(Interaction __instance)
	{
		return __instance != null && (bool)__instance;
	}

	// --- FarmPlot: PlantSeed & AddFertiliser ---
	// The seed selector immediately debits one seed after creating the flying
	// item. Only the host pays for the command when it reaches the plot.
	[HarmonyPostfix]
	[HarmonyPatch(typeof(ResourceCustomTarget), "Create", new Type[] {
		typeof(GameObject), typeof(Vector3), typeof(InventoryItem.ITEM_TYPE), typeof(Action), typeof(bool) })]
	private static void TrackSeedSelection(InventoryItem.ITEM_TYPE Item, Action Callback)
	{
		if (IsGuestCommit && Callback?.Target is FarmPlot plot && plot.ToDeposit != null &&
			plot.ToDeposit.Count > 0 && plot.ToDeposit[0].type == (int)Item)
			FarmSync.ExpectSeedDebit((int)Item);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FarmPlot), "PlantSeed")]
	private static bool GuestFarmPlantSeed(FarmPlot __instance)
	{
		if (!IsGuestCommit)
			return true;
		if (__instance == null || __instance.Structure == null || __instance.StructureInfo == null ||
			__instance.ToDeposit == null || __instance.ToDeposit.Count == 0)
			return false;
		int seedType = __instance.ToDeposit[0].type;
		__instance.ToDeposit.RemoveAt(0);
		__instance.HasChanged = true;
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.FarmPlant, __instance.StructureInfo.ID, __instance.StructureInfo.Type, __instance.StructureInfo.Position, seedType, (int)MpSession.RoomEpoch);
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FarmPlot), "AddFertiliser")]
	private static bool GuestFarmFertilize(FarmPlot __instance, InventoryItem.ITEM_TYPE chosenItem)
	{
		if (!IsGuestCommit || __instance?.StructureInfo == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.FarmFertilize, __instance.StructureInfo.ID, __instance.StructureInfo.Type, __instance.StructureInfo.Position, (int)chosenItem, (int)MpSession.RoomEpoch);
		return false;
	}

	// --- Kitchen / Cooking Fire / Follower Kitchen ---
	[HarmonyPostfix]
	[HarmonyPatch(typeof(UICookingFireMenuController), "OnRecipeChosen")]
	private static void GuestCookingFireQueue(UICookingFireMenuController __instance, InventoryItem.ITEM_TYPE recipe)
	{
		if (IsGuestCommit && __instance?._kitchenData != null)
		{
			StructuresData d = __instance._kitchenData;
			InteractSync.SendGuestAction(InteractSync.GuestActionOp.KitchenQueue, d.ID, d.Type, d.Position, (int)recipe);
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UICookingFireMenuController), "OnRecipeRemoved")]
	private static void GuestCookingFireUnqueue(UICookingFireMenuController __instance, int index)
	{
		if (IsGuestCommit && __instance?._kitchenData != null)
		{
			StructuresData d = __instance._kitchenData;
			InteractSync.SendGuestAction(InteractSync.GuestActionOp.KitchenUnqueue, d.ID, d.Type, d.Position, index);
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIFollowerKitchenMenuController), "AddToQueue")]
	private static void GuestFollowerKitchenQueue(UIFollowerKitchenMenuController __instance, InventoryItem.ITEM_TYPE meal)
	{
		if (IsGuestCommit && __instance?._structureInfo != null)
		{
			StructuresData d = __instance._structureInfo;
			InteractSync.SendGuestAction(InteractSync.GuestActionOp.KitchenQueue, d.ID, d.Type, d.Position, (int)meal);
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIFollowerKitchenMenuController), "RemoveFromQueue")]
	private static void GuestFollowerKitchenUnqueue(UIFollowerKitchenMenuController __instance, RecipeItem item)
	{
		if (IsGuestCommit && __instance?._structureInfo != null && __instance._queuedItems != null)
		{
			int idx = __instance._queuedItems.IndexOf(item);
			if (idx >= 0)
			{
				StructuresData d = __instance._structureInfo;
				InteractSync.SendGuestAction(InteractSync.GuestActionOp.KitchenUnqueue, d.ID, d.Type, d.Position, idx);
			}
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Kitchen), "MealFinishedCooking")]
	private static bool GuestKitchenMealFinished(Interaction_Kitchen __instance)
	{
		if (!IsGuestCommit || __instance?.StructureInfo == null)
		{
			return true;
		}
		int burned = (__instance.StructureInfo.QueuedMeals != null && __instance.StructureInfo.QueuedMeals.Count > 0 && __instance.StructureInfo.QueuedMeals[0].MealType == InventoryItem.ITEM_TYPE.MEAL_BURNED) ? 1 : 0;
		if (__instance.StructureInfo.QueuedMeals != null && __instance.StructureInfo.QueuedMeals.Count > 0)
		{
			__instance.StructureInfo.QueuedMeals.RemoveAt(0);
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.KitchenCook, __instance.StructureInfo.ID, __instance.StructureInfo.Type, __instance.transform.position, burned);
		return false;
	}

	// --- Refinery ---
	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIRefineryMenuController), "AddToQueue")]
	private static void GuestRefineryQueue(UIRefineryMenuController __instance, RefineryItem item)
	{
		if (IsGuestCommit && __instance?._structureInfo != null && item != null)
		{
			StructuresData d = __instance._structureInfo;
			InteractSync.SendGuestAction(InteractSync.GuestActionOp.RefineryQueue, d.ID, d.Type, d.Position, (int)item.Type, item.Variant);
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UIRefineryMenuController), "RemoveFromQueue")]
	private static void GuestRefineryUnqueue(UIRefineryMenuController __instance, RefineryItem item)
	{
		if (IsGuestCommit && __instance?._structureInfo != null && __instance._queuedItems != null)
		{
			int idx = __instance._queuedItems.IndexOf(item);
			if (idx >= 0)
			{
				StructuresData d = __instance._structureInfo;
				InteractSync.SendGuestAction(InteractSync.GuestActionOp.RefineryUnqueue, d.ID, d.Type, d.Position, idx);
			}
		}
	}

	// --- Prison ---
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Prison), "ImprisonFollower")]
	private static bool GuestPrisonImprison(Interaction_Prison __instance, FollowerBrain follower)
	{
		if (!IsGuestCommit || __instance == null || follower?.Info == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.PrisonImprison, __instance.StructureInfo?.ID ?? -1, __instance.StructureInfo?.Type ?? StructureBrain.TYPES.PRISON, __instance.transform.position, follower.Info.ID);
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Prison), "ReleaseFollower")]
	private static bool GuestPrisonRelease(Interaction_Prison __instance)
	{
		if (!IsGuestCommit || __instance == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.PrisonRelease, __instance.StructureInfo?.ID ?? -1, __instance.StructureInfo?.Type ?? StructureBrain.TYPES.PRISON, __instance.transform.position);
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Prison), "ReEducate")]
	private static bool GuestPrisonReeducate(Interaction_Prison __instance, ref System.Collections.IEnumerator __result)
	{
		if (!IsGuestCommit || __instance == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.PrisonReeducate, __instance.StructureInfo?.ID ?? -1, __instance.StructureInfo?.Type ?? StructureBrain.TYPES.PRISON, __instance.transform.position);
		__result = EmptyRoutine();
		return false;
	}

	// --- Crypt ---
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Crypt), "SpawnBody")]
	private static bool GuestCryptWithdraw(Interaction_Crypt __instance, FollowerInfo body)
	{
		if (!IsGuestCommit || __instance == null || body == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.CryptWithdraw, __instance.structureBrain?.Data?.ID ?? -1, __instance.structureBrain?.Data?.Type ?? StructureBrain.TYPES.CRYPT_1, __instance.transform.position, body.ID);
		return false;
	}

	// --- Demon Summoner ---
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_DemonSummoner), "OnFollowerChosenForConversion")]
	private static bool GuestDemonSummon(Interaction_DemonSummoner __instance, FollowerInfo followerInfo)
	{
		if (!IsGuestCommit || __instance == null || followerInfo == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.DemonSummon, __instance.StructureInfo?.ID ?? -1, __instance.StructureInfo?.Type ?? StructureBrain.TYPES.DEMON_SUMMONER, __instance.transform.position, followerInfo.ID);
		return false;
	}

	// --- Missionaries ---
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Missionaries), "OnSentFollowerOnMissionary")]
	private static bool GuestMissionarySend(Interaction_Missionaries __instance, FollowerInfo followerInfo, InventoryItem.ITEM_TYPE type)
	{
		if (!IsGuestCommit || __instance == null || followerInfo == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.MissionarySend, __instance.StructureInfo?.ID ?? -1, __instance.StructureInfo?.Type ?? StructureBrain.TYPES.MISSIONARY, __instance.transform.position, followerInfo.ID, (int)type);
		return false;
	}

	// --- Logistics Building ---
	[HarmonyPostfix]
	[HarmonyPatch(typeof(UILogisticsMenuController), "ConfirmLogistics")]
	private static void GuestLogisticsCommit(UILogisticsMenuController __instance)
	{
		if (!IsGuestCommit || __instance?.structureBrain?.Data == null)
		{
			return;
		}
		StructuresData d = __instance.structureBrain.Data;
		int slotIdx = Mathf.Max(0, d.LogisticSlots.Count - 1);
		if (slotIdx < d.LogisticSlots.Count)
		{
			int wireRoot = Api.ApiParity.ToWire(typeof(StructureBrain.TYPES).Name, (int)d.LogisticSlots[slotIdx].RootStructureType);
			int wireTarget = Api.ApiParity.ToWire(typeof(StructureBrain.TYPES).Name, (int)d.LogisticSlots[slotIdx].TargetStructureType);
			InteractSync.SendGuestAction(InteractSync.GuestActionOp.LogisticsCommit, d.ID, d.Type, d.Position, slotIdx, wireRoot, wireTarget);
		}
	}

	// --- Tailor ---
	[HarmonyPostfix]
	[HarmonyPatch(typeof(UITailorMenuController), "OnRecipeChosen")]
	private static void GuestTailorQueue(UITailorMenuController __instance, ClothingData recipe, string variant)
	{
		if (IsGuestCommit && __instance?.tailor?.Data != null && recipe != null)
		{
			StructuresData d = __instance.tailor.Data;
			InteractSync.SendGuestAction(InteractSync.GuestActionOp.TailorQueue, d.ID, d.Type, d.Position, (int)recipe.ClothingType, 0, 0, variant ?? "");
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UITailorMenuController), "OnRecipeRemoved")]
	private static void GuestTailorUnqueue(UITailorMenuController __instance, int index)
	{
		if (IsGuestCommit && __instance?.tailor?.Data != null)
		{
			StructuresData d = __instance.tailor.Data;
			InteractSync.SendGuestAction(InteractSync.GuestActionOp.TailorUnqueue, d.ID, d.Type, d.Position, index);
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Tailor), "MealFinishedCooking")]
	private static bool GuestTailorCook(Interaction_Tailor __instance, bool AddToInventory)
	{
		if (!IsGuestCommit || __instance?.Brain?.Data == null)
		{
			return true;
		}
		if (__instance.Brain.Data.QueuedClothings != null && __instance.Brain.Data.QueuedClothings.Count > 0)
		{
			__instance.Brain.Data.QueuedClothings.RemoveAt(0);
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.TailorCook, __instance.Brain.Data.ID, __instance.Brain.Data.Type, __instance.transform.position, AddToInventory ? 1 : 0);
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Tailor), "AssignFollowerClothing")]
	private static bool GuestTailorAssign(Interaction_Tailor __instance, Follower follower, FollowerClothingType clothingType, string variant)
	{
		if (!IsGuestCommit || __instance == null || follower?.Brain?.Info == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.TailorAssign, __instance.Brain?.Data?.ID ?? -1, __instance.Brain?.Data?.Type ?? StructureBrain.TYPES.TAILOR, __instance.transform.position, follower.Brain.Info.ID, (int)clothingType, 0, variant ?? "");
		return false;
	}

	// --- Trait Manipulator ---
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_TraitManipulator), "ManipulateFollower")]
	private static bool GuestTraitManipulate(Interaction_TraitManipulator __instance, FollowerBrain follower, UITraitManipulatorMenuController.Type selectionType, FollowerTrait.TraitType traitType)
	{
		if (!IsGuestCommit || __instance == null || follower?.Info == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.TraitManipulate, __instance.StructureInfo?.ID ?? -1, __instance.StructureInfo?.Type ?? StructureBrain.TYPES.TRAIT_MANIPULATOR_1, __instance.transform.position, follower.Info.ID, (int)selectionType, (int)traitType);
		return false;
	}

	// --- Mating Tent ---
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_MatingTent), "SexyTimeIE")]
	private static bool GuestMatingStart(Interaction_MatingTent __instance, ref System.Collections.IEnumerator __result)
	{
		if (!IsGuestCommit || __instance == null || __instance.follower1?.Brain?.Info == null || __instance.follower2?.Brain?.Info == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.MatingStart, -1, StructureBrain.TYPES.MATING_TENT, __instance.transform.position, __instance.follower1.Brain.Info.ID, __instance.follower2.Brain.Info.ID);
		GameManager.GetInstance()?.OnConversationEnd();
		__result = EmptyRoutine();
		return false;
	}

	// --- Ranch / Hutch / Chopping Block ---
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Ranch), "AddAnimal", new Type[] { typeof(StructuresData.Ranchable_Animal), typeof(Action) })]
	private static bool GuestRanchDeposit(Interaction_Ranch __instance, StructuresData.Ranchable_Animal animal, Action callback)
	{
		if (!IsGuestCommit || __instance == null || animal == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.RanchDeposit, __instance.Brain?.Data?.ID ?? -1, __instance.Brain?.Data?.Type ?? StructureBrain.TYPES.RANCH, __instance.transform.position, (int)animal.Type, animal.Ears, animal.Head);
		callback?.Invoke();
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_RanchHutch), "StartMating")]
	private static bool GuestRanchMate(Interaction_RanchHutch __instance, StructuresData.Ranchable_Animal parent1, StructuresData.Ranchable_Animal parent2, ref System.Collections.IEnumerator __result)
	{
		if (!IsGuestCommit || __instance == null || parent1 == null || parent2 == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.RanchMate, __instance.Brain?.Data?.ID ?? -1, __instance.Brain?.Data?.Type ?? StructureBrain.TYPES.RANCH_HUTCH, __instance.transform.position, parent1.ID, parent2.ID);
		__result = EmptyRoutine();
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_RanchChoppingBlock), "SacrificeRanchableRoutine")]
	private static bool GuestRanchSacrifice(Interaction_RanchChoppingBlock __instance, Interaction_Ranchable animal, ref System.Collections.IEnumerator __result)
	{
		if (!IsGuestCommit || __instance == null || animal?.Animal == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.RanchSacrifice, -1, StructureBrain.TYPES.RANCH_CHOPPING_BLOCK, __instance.transform.position, animal.Animal.ID);
		__result = EmptyRoutine();
		return false;
	}

	// --- Reap Souls ---
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_ReapSouls), "ReapSoul")]
	private static bool GuestReapSouls(Interaction_ReapSouls __instance, List<FollowerInfo> followerInfos, ref System.Collections.IEnumerator __result)
	{
		if (!IsGuestCommit || __instance == null || followerInfos == null || followerInfos.Count < 3)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.ReapSouls, -1, StructureBrain.TYPES.NONE, __instance.transform.position, followerInfos[0].ID, followerInfos[1].ID, followerInfos[2].ID);
		__result = EmptyRoutine();
		return false;
	}

	// --- Tier A Shops: Trader / SeedShop / FishermanRatoo / Gofernon / WoolShrine / FlowerPot ---
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Trader), "FinalizeTransaction")]
	private static bool GuestTraderFinalize(Interaction_Trader __instance, InventoryItem.ITEM_TYPE itemType, int cost)
	{
		if (!IsGuestCommit || __instance == null)
		{
			return true;
		}
		// FinalizeTransaction(BLACK_GOLD, goldAmount) is Sell; FinalizeTransaction(boughtItem, 1) is Buy
		if (itemType == InventoryItem.ITEM_TYPE.BLACK_GOLD)
		{
			// Sell already deducted on Guest in DoSell lambda; host needs to know sold item (reconciled via InventorySync on TraderSell below)
			return false;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.TraderBuy, -1, StructureBrain.TYPES.NONE, __instance.transform.position, (int)itemType, cost);
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_SeedShop), "FinalizeTransaction")]
	private static bool GuestSeedShopFinalize(Interaction_SeedShop __instance, InventoryItem.ITEM_TYPE itemType, int amount)
	{
		if (!IsGuestCommit || __instance == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.SeedShopBuy, -1, StructureBrain.TYPES.NONE, __instance.transform.position, (int)itemType, amount);
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_FishermanRatoo), "GiveItem")]
	private static bool GuestFishermanGive(Interaction_FishermanRatoo __instance, InventoryItem.ITEM_TYPE toGive, ref System.Collections.IEnumerator __result)
	{
		if (!IsGuestCommit || __instance == null)
		{
			return true;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.FishermanGive, -1, StructureBrain.TYPES.NONE, __instance.transform.position, (int)toGive);
		__result = EmptyRoutine();
		return false;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIManager), "ShowItemSelector", new Type[] { typeof(PlayerFarming), typeof(List<InventoryItem.ITEM_TYPE>), typeof(ItemSelector.Params), typeof(bool) })]
	private static void WrapGuestShopItemSelectors(UIItemSelectorOverlayController __result)
	{
		if (!IsGuestCommit || (UnityEngine.Object)(object)__result == null)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		Interaction current = local?.interactor?.CurrentInteraction;
		if (current == null)
		{
			return;
		}
		if (current is Interaction_WoolShrine woolShrine)
		{
			__result.OnItemChosen = (Action<InventoryItem.ITEM_TYPE>)Delegate.Combine(__result.OnItemChosen, (Action<InventoryItem.ITEM_TYPE>)((InventoryItem.ITEM_TYPE item) =>
			{
				if (IsGuestCommit)
				{
					InteractSync.SendGuestAction(InteractSync.GuestActionOp.WoolShrineDeposit, -1, StructureBrain.TYPES.NONE, woolShrine.transform.position, (int)item);
				}
			}));
		}
		else if (current is Interaction_FlowerPotWoolhaven flowerPot)
		{
			__result.OnItemChosen = (Action<InventoryItem.ITEM_TYPE>)Delegate.Combine(__result.OnItemChosen, (Action<InventoryItem.ITEM_TYPE>)((InventoryItem.ITEM_TYPE item) =>
			{
				if (IsGuestCommit)
				{
					InteractSync.SendGuestAction(InteractSync.GuestActionOp.FlowerPotDeposit, -1, StructureBrain.TYPES.NONE, flowerPot.transform.position, (int)item);
				}
			}));
		}
		else if (current is Interaction_Trader trader && __result._params.Context == ItemSelector.Context.Sell)
		{
			__result.OnItemChosen = (Action<InventoryItem.ITEM_TYPE>)Delegate.Combine(__result.OnItemChosen, (Action<InventoryItem.ITEM_TYPE>)((InventoryItem.ITEM_TYPE item) =>
			{
				if (IsGuestCommit)
				{
					InteractSync.SendGuestAction(InteractSync.GuestActionOp.TraderSell, -1, StructureBrain.TYPES.NONE, trader.transform.position, (int)item);
				}
			}));
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UIManager), "ShowItemSelector", new Type[] { typeof(PlayerFarming), typeof(List<InventoryItem>), typeof(ItemSelector.Params) })]
	private static void WrapGuestShopItemSelectorsList(UIItemSelectorOverlayController __result)
	{
		if (!IsGuestCommit || (UnityEngine.Object)(object)__result == null)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		Interaction current = local?.interactor?.CurrentInteraction;
		if (current is Interaction_GofernonRotburn gofernon)
		{
			__result.OnItemChosen = (Action<InventoryItem.ITEM_TYPE>)Delegate.Combine(__result.OnItemChosen, (Action<InventoryItem.ITEM_TYPE>)((InventoryItem.ITEM_TYPE item) =>
			{
				if (IsGuestCommit)
				{
					int price = __result.CostProvider != null ? (__result.CostProvider(item)?.SellPriceActual ?? 0) : 0;
					InteractSync.SendGuestAction(InteractSync.GuestActionOp.GofernonBuy, -1, StructureBrain.TYPES.NONE, gofernon.transform.position, (int)item, price);
				}
			}));
		}
	}

	private static readonly FieldInfo CollapsedBedField = AccessTools.Field(typeof(interaction_CollapsedBed), "bed");

	private static readonly FieldInfo CollapsedBedWoodCostField = AccessTools.Field(typeof(interaction_CollapsedBed), "WoodCost");

	private static readonly FieldInfo RepairStructureField = AccessTools.Field(typeof(Interaction_RepairStructure), "structure");

	private static readonly FieldInfo RepairCostTypeField = AccessTools.Field(typeof(Interaction_RepairStructure), "costType");

	private static readonly FieldInfo RepairCostField = AccessTools.Field(typeof(Interaction_RepairStructure), "cost");

	// --- Collapsed Bed / Repair Structure / Extinguish Structure ---
	[HarmonyPostfix]
	[HarmonyPatch(typeof(interaction_CollapsedBed), "OnCook")]
	private static void GuestCollapsedBedRepaired(interaction_CollapsedBed __instance)
	{
		if (!MpSession.IsClient || !MpSession.Connected || InteractSync.Replaying || __instance == null)
		{
			return;
		}
		Interaction_Bed bed = CollapsedBedField?.GetValue(__instance) as Interaction_Bed;
		StructuresData data = bed?.StructureBrain?.Data;
		int woodCost = (CollapsedBedWoodCostField?.GetValue(__instance) is float f) ? Mathf.RoundToInt(f) : 0;
		if (data != null)
		{
			InteractSync.SendGuestAction(InteractSync.GuestActionOp.RepairStructure, data.ID, data.Type, data.Position, (int)InventoryItem.ITEM_TYPE.LOG, woodCost, 1);
		}
		else
		{
			InteractSync.SendGuestAction(InteractSync.GuestActionOp.RepairStructure, -1, StructureBrain.TYPES.BED, __instance.transform.position, (int)InventoryItem.ITEM_TYPE.LOG, woodCost, 1);
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_RepairStructure), "OnCook")]
	private static void GuestStructureRepaired(Interaction_RepairStructure __instance)
	{
		if (!MpSession.IsClient || !MpSession.Connected || InteractSync.Replaying || __instance == null)
		{
			return;
		}
		Structure st = (RepairStructureField?.GetValue(__instance) as Structure) ?? __instance.GetComponent<Structure>();
		StructuresData data = st?.Brain?.Data;
		int costType = (RepairCostTypeField?.GetValue(__instance) is InventoryItem.ITEM_TYPE ct) ? (int)ct : 0;
		int cost = (RepairCostField?.GetValue(__instance) is int c) ? c : 0;
		if (data != null)
		{
			InteractSync.SendGuestAction(InteractSync.GuestActionOp.RepairStructure, data.ID, data.Type, data.Position, costType, cost, 0);
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_RepairStructure), "Defrost")]
	private static void GuestStructureDefrosted(Interaction_RepairStructure __instance)
	{
		if (!MpSession.IsClient || !MpSession.Connected || InteractSync.Replaying || __instance == null)
		{
			return;
		}
		Structure st = (RepairStructureField?.GetValue(__instance) as Structure) ?? __instance.GetComponent<Structure>();
		StructuresData data = st?.Brain?.Data;
		int costType = (RepairCostTypeField?.GetValue(__instance) is InventoryItem.ITEM_TYPE ct) ? (int)ct : 0;
		int cost = (RepairCostField?.GetValue(__instance) is int c) ? c : 0;
		if (data != null)
		{
			InteractSync.SendGuestAction(InteractSync.GuestActionOp.RepairStructure, data.ID, data.Type, data.Position, costType, cost, 2);
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(StructureBrain), "SetExtinguished")]
	private static void GuestStructureExtinguished(StructureBrain __instance)
	{
		if (!MpSession.IsClient || !MpSession.Connected || InteractSync.Replaying || StructureSync.Applying || __instance?.Data == null)
		{
			return;
		}
		InteractSync.SendGuestAction(InteractSync.GuestActionOp.ExtinguishStructure, __instance.Data.ID, __instance.Data.Type, __instance.Data.Position);
	}

	private static System.Collections.IEnumerator EmptyRoutine()
	{
		yield break;
	}
}
