using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class StructurePatches
{
	internal struct BuildSiteFinishState
	{
		public int SiteId;

		public Vector3 SitePos;

		public Vector2Int GridPos;

		public StructureBrain.TYPES ToBuildType;

		public FollowerLocation Location;

		public bool Valid;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlacementRegion), "Build")]
	private static void Placing()
	{
		StructureSync.EnterPlacement();
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(PlacementRegion), "Build")]
	private static void Placed(PlacementRegion __instance, StructureBrain.TYPES StructureType, Vector3 Position, Vector2Int GridPosition, Vector2Int Bounds)
	{
		StructureSync.ExitPlacement();
		StructureSync.LocalBuilt(__instance, StructureType, Position, GridPosition, Bounds);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(StructuresData), "CreateStructure", new Type[]
	{
		typeof(FollowerLocation),
		typeof(Vector3),
		typeof(Vector2Int)
	})]
	private static void PreserveForcedHostStructureId(StructuresData __instance)
	{
		if (__instance == null)
			return;
		if (!StructureSync.Applying || StructureSync.ForcedNextStructureId <= 0)
		{
			if (MpSession.IsClient && MpSession.Connected)
				__instance.ID = StructureSync.NextGuestId();
			return;
		}
		int forcedId = StructureSync.ForcedNextStructureId;
		StructureSync.ForcedNextStructureId = 0;
		__instance.ID = forcedId;
		if (forcedId < StructureSync.GuestIdStart && DataManager.Instance != null && DataManager.Instance.StructureID < forcedId)
		{
			DataManager.Instance.StructureID = forcedId;
		}
		if (StructureSync.ForcedNextStructureOffset.HasValue)
		{
			__instance.Offset = StructureSync.ForcedNextStructureOffset.Value;
			StructureSync.ForcedNextStructureOffset = null;
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Structure), "CreateStructure", new Type[]
	{
		typeof(FollowerLocation),
		typeof(Vector3),
		typeof(Vector2Int),
		typeof(bool),
		typeof(bool)
	})]
	private static bool SkipDuplicateUnsavedStructureCreate(Structure __instance, bool save)
	{
		if (!save && __instance != null && __instance.Brain?.Data != null && __instance.Brain.Data.Type == __instance.Type && !__instance.Brain.Data.Destroyed)
		{
			return false;
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(StructureBrain), "GetOrCreateBrain")]
	private static void PreventStructureBrainTypeCollision(StructuresData data)
	{
		if (data == null || !StructureBrain.TryFindBrainByID(in data.ID, out StructureBrain existing) || existing?.Data == null || existing.Data.Type == data.Type)
		{
			return;
		}
		DataManager dm = DataManager.Instance;
		if (dm == null)
		{
			return;
		}
		int oldId = data.ID;
		if (MpSession.IsClient && MpSession.Connected)
			data.ID = StructureSync.NextGuestId();
		else
			do { data.ID = ++dm.StructureID; } while (StructureBrain.TryFindBrainByID(in data.ID, out _));
		MpLog.Warn($"prevented StructureBrain ID collision: {data.Type} wanted id {oldId} held by {existing.Data.Type}; reassigned to {data.ID}");
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Structures_BuildSite), "Build")]
	private static void SiteFinishing(Structures_BuildSite __instance, out BuildSiteFinishState __state)
	{
		StructureSync.EnterPlacement();
		__state = CaptureSite(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Structures_BuildSite), "Build")]
	private static void SiteFinished(BuildSiteFinishState __state)
	{
		StructureSync.ExitPlacement();
		if (__state.Valid)
		{
			StructureSync.HostSiteBuilt(__state.SiteId, __state.SitePos, __state.GridPos, __state.ToBuildType, __state.Location);
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Structures_BuildSiteProject), "Build")]
	private static void ProjectFinishing(Structures_BuildSiteProject __instance, out BuildSiteFinishState __state)
	{
		StructureSync.EnterPlacement();
		__state = CaptureSite(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Structures_BuildSiteProject), "Build")]
	private static void ProjectFinished(BuildSiteFinishState __state)
	{
		StructureSync.ExitPlacement();
		if (__state.Valid)
		{
			StructureSync.HostSiteBuilt(__state.SiteId, __state.SitePos, __state.GridPos, __state.ToBuildType, __state.Location);
		}
	}

	private static BuildSiteFinishState CaptureSite(StructureBrain brain)
	{
		if (brain?.Data == null)
		{
			return default;
		}
		return new BuildSiteFinishState
		{
			SiteId = brain.Data.ID,
			SitePos = brain.Data.Position,
			GridPos = brain.Data.GridTilePosition,
			ToBuildType = brain.Data.ToBuildType,
			Location = brain.Data.Location,
			Valid = true
		};
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(StructureManager), "AddStructure")]
	private static void Added(FollowerLocation location, StructuresData data, bool save)
	{
		if (save)
		{
			StructureSync.LocalAdded(location, data, save);
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Structures_BuildSite), "BuildProgress", MethodType.Setter)]
	private static void SiteProgress(Structures_BuildSite __instance, float value)
	{
		StructureSync.LocalProgress(__instance, value);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Structures_BuildSiteProject), "BuildProgress", MethodType.Setter)]
	private static void ProjectProgress(Structures_BuildSiteProject __instance, float value)
	{
		StructureSync.LocalProgress(__instance, value);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(StructureManager), "RemoveStructure")]
	private static bool Removed(StructureBrain brain)
	{
		if (!StructureSync.Applying && GuestMirror.SkipInSimulation("removal"))
		{
			return false;
		}
		StructureSync.LocalRemoved(brain);
		return true;
	}

	// Defensive null-guards against stale/transitioning world structures causing NRE storms

	private static readonly MethodInfo BeganFishingMethod = AccessTools.Method(typeof(Interaction_Fishing), "BeganFishingIE", new Type[] { typeof(PlayerFarming) });

	private static readonly FieldInfo FishingWaitCoroutineField = AccessTools.Field(typeof(Interaction_Fishing), "waitForPlayersCoroutine");

	private static readonly FieldInfo FishingStatesField = AccessTools.Field(typeof(Interaction_Fishing), "states");

	private static readonly FieldInfo FishingOverlaysField = AccessTools.Field(typeof(Interaction_Fishing), "_fishingOverlayControllerUI");

	private static readonly FieldInfo FishingActivatedField = AccessTools.Field(typeof(Interaction_Fishing), "Activated");

	internal static bool IsFishingStarting(Interaction_Fishing spot) =>
		spot != null && (FishingWaitCoroutineField?.GetValue(spot) != null ||
			(FishingActivatedField?.GetValue(spot) is bool activated && activated));

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Fishing), "SpawnFish", new Type[]
	{
		typeof(int),
		typeof(bool)
	})]
	private static bool SafeFishingSpawnFish(Interaction_Fishing __instance)
	{
		return __instance != null && __instance.FishingSpot != null;
	}

	// Fishable.Update indexes States for every player. Only the two vanilla slots
	// have hooks, so extra party members must remain idle on this machine.
	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_Fishing), "Start")]
	private static void PrepareFishingSlots(ref StateMachine.State[] ___states)
	{
		if (!MpSession.Active || ___states == null) return;
		int first = ___states.Length;
		if (first >= 4) return;
		Array.Resize(ref ___states, 4);
		for (int i = first; i < ___states.Length; i++)
			___states[i] = StateMachine.State.Idle;
	}

	// The native cancel loop indexes fixed-size hook/line arrays, even with
	// additional network players. Do not change the global party count.
	[HarmonyTranspiler]
	[HarmonyPatch(typeof(Interaction_Fishing), "UpdatePlayer")]
	private static IEnumerable<CodeInstruction> LimitFishingCancel(IEnumerable<CodeInstruction> instructions)
	{
		var count = AccessTools.Field(typeof(PlayerFarming), nameof(PlayerFarming.playersCount));
		foreach (var instruction in instructions)
		{
			yield return instruction;
			if (instruction.LoadsField(count))
			{
				yield return new CodeInstruction(OpCodes.Ldc_I4_2);
				yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Math), nameof(Math.Min), new[] { typeof(int), typeof(int) }));
			}
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Fishing), "OnInteract")]
	private static bool ProtectActiveCast(Interaction_Fishing __instance, StateMachine state, bool ___Activated)
	{
		if (!MpSession.Connected) return true;
		var local = Slots.Local;
		int index = PlayerFarming.players.IndexOf(local);
		bool allowed = local != null && state == local.state && !___Activated && index >= 0 && index < 2 &&
			__instance.States[index] == StateMachine.State.Idle;
		if (allowed) FishingCatchSync.TrackSpot(__instance);
		return allowed;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Fishing), "UpdatePlayer")]
	private static bool FishingIgnoreRemotePuppet(Interaction_Fishing __instance, int playerIndex)
	{
		if (!MpSession.Connected || PlayerFarming.players == null || playerIndex < 0 || playerIndex >= PlayerFarming.players.Count)
		{
			return true;
		}
		if (playerIndex >= 2 || Slots.IsRemote(PlayerFarming.players[playerIndex]) ||
			__instance.States[playerIndex] == StateMachine.State.FoundItem)
		{
			return false;
		}
		if (__instance != null)
		{
			bool activated = FishingActivatedField?.GetValue(__instance) is bool b && b;
			bool nonIdle = __instance.States != null && playerIndex < __instance.States.Length && __instance.States[playerIndex] != StateMachine.State.Idle;
			if ((activated || nonIdle) && FishingOverlaysField?.GetValue(__instance) is System.Collections.IList overlays)
			{
				// BeganFishingIE yields 1 WaitForEndOfFrame before adding this player's overlay; skip UpdatePlayer
				// while the overlay slot does not exist yet so _fishingOverlayControllerUI[playerIndex] never throws.
				if (overlays.Count <= playerIndex)
				{
					return false;
				}
				// Cancel loop iterates 0..PlayerFarming.playersCount-1; pad trailing null slots so Host (index 0)
				// never gets ArgumentOutOfRangeException on index 1 when cancelling.
				while (overlays.Count < Math.Min(2, PlayerFarming.playersCount))
				{
					overlays.Add(null);
				}
			}
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Fishing), "CastLine")]
	private static void FishingBypassCoopCastBarrier(Interaction_Fishing __instance, int playerIndex)
	{
		// CastLineIE spins forever waiting for count(states == Casting) >= PlayerFarming.playersCount.
		// Temporarily mark remote puppet slots as Casting while CastLineIE runs its synchronous frame-0 barrier check.
		if (!MpSession.Connected || __instance == null || PlayerFarming.players == null)
		{
			return;
		}
		if (FishingStatesField?.GetValue(__instance) is StateMachine.State[] states)
		{
			for (int i = 0; i < PlayerFarming.players.Count && i < states.Length; i++)
			{
				if (i != playerIndex && Slots.IsRemote(PlayerFarming.players[i]))
				{
					states[i] = StateMachine.State.Casting;
				}
			}
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Interaction_Fishing), "CastLine")]
	private static void FishingRestoreRemoteStateAfterCast(Interaction_Fishing __instance, int playerIndex)
	{
		// CastLineIE passed the frame-0 barrier inside StartCoroutine; restore remote slot to Idle
		// so Fishable.Update ignores the remote hook and FishCaughtIE / NoCatch barriers pass immediately.
		if (!MpSession.Connected || __instance == null || PlayerFarming.players == null)
		{
			return;
		}
		if (FishingStatesField?.GetValue(__instance) is StateMachine.State[] states)
		{
			for (int i = 0; i < PlayerFarming.players.Count && i < states.Length; i++)
			{
				if (i != playerIndex && Slots.IsRemote(PlayerFarming.players[i]))
				{
					states[i] = StateMachine.State.Idle;
				}
			}
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Fishing), "IsClosestFish")]
	private static bool FishingIgnoreRemoteHook(int playerIndex, ref bool __result)
	{
		if (!MpSession.Connected || PlayerFarming.players == null || playerIndex < 0 || playerIndex >= PlayerFarming.players.Count)
		{
			return true;
		}
		if (Slots.IsRemote(PlayerFarming.players[playerIndex]))
		{
			__result = false;
			return false;
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Fishing), "WaitForPlayersToArriveIE")]
	private static bool SinglePlayerFishingArrive(Interaction_Fishing __instance, Action callback, ref IEnumerator __result)
	{
		if (!MpSession.Connected || __instance == null)
		{
			return true;
		}
		__result = LocalPlayerFishingArriveRoutine(__instance, callback);
		return false;
	}

	private static IEnumerator LocalPlayerFishingArriveRoutine(Interaction_Fishing fishing, Action callback)
	{
		PlayerFarming local = fishing.playerFarming ?? Slots.Local;
		if (local == null)
		{
			FishingWaitCoroutineField?.SetValue(fishing, null);
			yield break;
		}
		if (Slots.IsRemote(local))
		{
			local = Slots.Local;
		}
		if (local == null)
		{
			FishingWaitCoroutineField?.SetValue(fishing, null);
			yield break;
		}
		bool arrived = false;
		local.GoToAndStop(fishing.transform.position, fishing.gameObject, IdleOnEnd: false, DisableCollider: false, () =>
		{
			arrived = true;
		}, 5f, forcePositionOnTimeout: true, null, groupAction: false, groupAbortCurrentGoto: false, groupLeader: true);
		// StartCoroutine assigns waitForPlayersCoroutine after its first yield, even when already at the spot.
		yield return null;
		float until = Time.unscaledTime + 5.5f;
		while (!arrived && local != null && local.GoToAndStopping && Time.unscaledTime < until)
		{
			yield return null;
		}
		if (local != null && local.GoToAndStopping)
		{
			local.AbortGoTo();
		}
		FishingWaitCoroutineField?.SetValue(fishing, null);
		int localIndex = (PlayerFarming.players != null) ? PlayerFarming.players.IndexOf(local) : 0;
		if (localIndex < 0)
		{
			localIndex = 0;
		}
		if (FishingStatesField?.GetValue(fishing) is StateMachine.State[] states && PlayerFarming.players != null)
		{
			for (int i = 0; i < PlayerFarming.players.Count && i < states.Length; i++)
			{
				if (Slots.IsRemote(PlayerFarming.players[i]))
				{
					states[i] = StateMachine.State.Idle;
				}
			}
		}
		// BeganFishingIE appends the instantiated overlay via .Add() and immediately indexes [playerIndex].
		// Pad leading nulls up to localIndex so Guest (index 1) lands at _fishingOverlayControllerUI[1].
		System.Collections.IList overlays = FishingOverlaysField?.GetValue(fishing) as System.Collections.IList;
		if (overlays != null)
		{
			overlays.Clear();
			for (int i = 0; i < localIndex; i++)
			{
				overlays.Add(null);
			}
		}
		// Also clear any stale null menus/InMenu flag before starting so UIManager.MenusBlocked doesn't kill Cast input.
		MenuPatches.PruneStaleMenus();
		if (BeganFishingMethod != null && BeganFishingMethod.Invoke(fishing, new object[] { local }) is IEnumerator began)
		{
			yield return fishing.StartCoroutine(began);
			if (overlays != null)
			{
				while (overlays.Count < Math.Min(2, PlayerFarming.playersCount))
				{
					overlays.Add(null);
				}
			}
		}
		else
		{
			callback?.Invoke();
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FarmPlot), "GetLabel")]
	private static bool SafeFarmPlotGetLabel(FarmPlot __instance)
	{
		if (__instance == null)
		{
			return false;
		}
		if (__instance.StructureBrain == null)
		{
			__instance.Label = "";
			__instance.Interactable = false;
			return false;
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(FarmPlot), "OnBrainAssigned")]
	private static bool SafeFarmPlotBrainAssigned(FarmPlot __instance)
	{
		return __instance != null && __instance.Structure != null && __instance.Structure.Brain is Structures_FarmerPlot;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Woodcutting), "OnBrainAssigned")]
	private static bool SafeWoodcuttingBrainAssigned(Interaction_Woodcutting __instance)
	{
		return __instance != null && __instance.Structure != null && __instance.Structure.Brain is Structures_Tree;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Woodcutting), "OnChoppedDown")]
	private static bool SafeWoodcuttingChoppedDown(Interaction_Woodcutting __instance)
	{
		return __instance != null && __instance.StructureBrain != null;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Berries), "OnBrainAssigned")]
	private static bool SafeBerriesBrainAssigned(Interaction_Berries __instance)
	{
		if (__instance == null || __instance.Structure == null || !(__instance.Structure.Brain is Structures_BerryBush brain))
			return false;
		__instance.StructureBrain = brain;
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Berries), "BerryRummage")]
	private static bool GuestPickingTick(Interaction_Berries __instance) => BerrySync.BeforeRummage(__instance);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Berries), "OnRemovalProgressChanged")]
	private static void SharePickingProgress(Interaction_Berries __instance) => BerrySync.Share(__instance);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Berries), "OnDisableInteraction")]
	private static void EndGuestPicking(Interaction_Berries __instance) => BerrySync.StopPicking(__instance);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Berries), "PickedBerries")]
	private static bool SafeBerriesPicked(Interaction_Berries __instance)
	{
		return __instance != null && __instance.StructureBrain != null;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Structure), "OnDie")]
	private static bool SafeStructureOnDie(Structure __instance, GameObject Attacker)
	{
		return __instance != null && __instance.Structure_Info != null && Attacker != null;
	}
}
