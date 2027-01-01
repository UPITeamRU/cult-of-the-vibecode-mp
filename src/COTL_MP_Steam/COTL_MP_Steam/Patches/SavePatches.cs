using System;
using COTL_MP_Steam.Session;
using HarmonyLib;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch(typeof(SaveAndLoad))]
internal static class SavePatches
{
	[HarmonyPrefix]
	[HarmonyPatch("Save", new Type[] { })]
	private static bool GuestNeverSaves()
	{
		return !MpSession.IsClient;
	}

	[HarmonyPrefix]
	[HarmonyPatch("Save", new Type[] { typeof(string) })]
	private static bool GuestNeverSavesNamed()
	{
		return !MpSession.IsClient;
	}

	[HarmonyPrefix]
	[HarmonyPatch("Saving")]
	private static bool GuestNeverWrites()
	{
		return !MpSession.IsClient;
	}
}
