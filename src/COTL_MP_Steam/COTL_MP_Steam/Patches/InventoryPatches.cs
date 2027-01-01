using System;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class InventoryPatches
{
	[HarmonyPrefix]
	[HarmonyPatch(typeof(PickUp), "PickMeUp")]
	private static void OnPickMeUp(PickUp __instance)
	{
		InventorySync.OnLocalPickMeUp(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Inventory), "AddItem", new Type[]
	{
		typeof(int),
		typeof(int),
		typeof(bool)
	})]
	private static void OnAddItem()
	{
		if (MpSession.IsHost)
		{
			InventorySync.MarkDirty();
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Inventory), "ChangeItemQuantity", new Type[]
	{
		typeof(int),
		typeof(int),
		typeof(int)
	})]
	private static bool SkipClientReplayInventoryDelta(int type, int quantity, int reserved)
	{
		return !(MpSession.IsClient && (RitualSync.ReplayActive || FarmSync.ConsumeSeedDebit(type, quantity, reserved)));
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Inventory), "ChangeItemQuantity", new Type[]
	{
		typeof(int),
		typeof(int),
		typeof(int)
	})]
	private static void OnChangeItemQuantity()
	{
		if (MpSession.IsHost)
		{
			InventorySync.MarkDirty();
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Inventory), "SetItemQuantity")]
	private static void OnSetItemQuantity()
	{
		if (MpSession.IsHost)
		{
			InventorySync.MarkDirty();
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Inventory), "RemoveAll")]
	private static void OnRemoveAll()
	{
		if (MpSession.IsHost)
		{
			InventorySync.MarkDirty();
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Inventory), "Souls", MethodType.Setter)]
	private static void OnSoulsChanged()
	{
		if (MpSession.IsHost)
		{
			InventorySync.MarkDirty();
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(FollowerTask_Drink), "ClaimReservations")]
	private static void OnDrinkClaimReservations()
	{
		if (MpSession.IsHost)
		{
			InventorySync.MarkDirty();
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(FollowerTask_Drink), "ReleaseReservations")]
	private static void OnDrinkReleaseReservations()
	{
		if (MpSession.IsHost)
		{
			InventorySync.MarkDirty();
		}
	}
}
