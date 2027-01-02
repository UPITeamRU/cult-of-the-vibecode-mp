using System.Collections.Generic;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using MMRoomGeneration;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class PuppetWorldPatches
{
	private static float _nextHostLeadsNotice;

	[HarmonyPrefix]
	[HarmonyPatch(typeof(RoomLockController), "OnTriggerExit2D")]
	private static bool OnlyLocalPlayerCanLockRoom(Collider2D collision)
	{
		return !MpSession.Connected || collision == null || !Slots.IsRemote(collision.GetComponent<PlayerFarming>());
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interactor), "Update")]
	private static bool PuppetsShowNoPrompt(Interactor __instance)
	{
		PlayerFarming playerFarming = __instance.playerFarming;
		if (playerFarming == null || !Slots.IsRemote(playerFarming))
		{
			return true;
		}
		if (__instance.indicator != null && __instance.indicator.IsActive)
		{
			__instance.indicator.Deactivate();
		}
		if (__instance.CurrentInteraction != null)
		{
			__instance.CurrentInteraction.OnBecomeNotCurrent(playerFarming);
			__instance.CurrentInteraction = null;
			__instance.PreviousInteraction = null;
		}
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerFarming), "IsAnyPlayerCarryingBody")]
	private static bool PuppetCarryingDoesNotHoldTheDoors(ref bool __result)
	{
		return !OnlyLocalStateIs(ref __result, StateMachine.State.Idle_CarryingBody, StateMachine.State.Moving_CarryingBody);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(PlayerFarming), "IsAnyPlayerChargingSnowball")]
	private static bool PuppetSnowballDoesNotHoldTheDoors(ref bool __result)
	{
		return !OnlyLocalStateIs(ref __result, StateMachine.State.ChargingSnowball, StateMachine.State.ChargingSnowball);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(Onboarding), "Start")]
	private static void OnboardingSettledTheGates()
	{
		GoopDoorSync.Diagnose();
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(BaseGoopDoor), "DoorUp")]
	private static bool PuppetDoesNotHoldTheGoopDoorUp(PlayerFarming contributor)
	{
		if (!MpSession.Active || contributor == null || !Slots.IsRemote(contributor))
		{
			return true;
		}
		MpLog.Info("the other player picked something up; not holding our goop door for their puppet");
		return false;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(BaseGoopDoor), "BlockGoopDoor")]
	private static void GoopDoorWentUp(string loc)
	{
		if (MpSession.Active)
		{
			MpLog.Info("goop door blocked with '" + loc + "'");
		}
		GoopDoorSync.LocalBlocked(loc);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(BaseGoopDoor), "UnblockGoopDoor")]
	private static void GoopDoorCameDown()
	{
		GoopDoorSync.LocalUnblocked();
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnterBuilding), "CheckDoorInitialization")]
	private static bool PuppetStandingOnADoorDoesNotStallIt(EnterBuilding __instance)
	{
		if (!MpSession.Active || __instance._doorInitialized)
		{
			return true;
		}
		Collider2D collider = __instance._collider;
		if (collider == null)
		{
			return true;
		}
		List<Collider2D> list = new List<Collider2D>();
		Physics2D.OverlapCollider(collider, default(ContactFilter2D).NoFilter(), list);
		foreach (PlayerFarming player in PlayerFarming.players)
		{
			if (!(player == null) && !Slots.IsRemote(player))
			{
				Collider2D component = player.GetComponent<Collider2D>();
				if (component != null && list.Contains(component))
				{
					return false;
				}
			}
		}
		__instance._doorInitialized = true;
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_Ranchable), "IsAnyRanchableInPlayerInteraction")]
	private static bool AnUnheldLeashDoesNotHoldTheDoors(ref bool __result)
	{
		if (!MpSession.Active)
		{
			return true;
		}
		__result = false;
		foreach (Interaction_Ranchable ranchable in Interaction_Ranchable.Ranchables)
		{
			if (ranchable == null)
			{
				continue;
			}
			Interaction_Ranchable.State currentState = ranchable.CurrentState;
			if (currentState == Interaction_Ranchable.State.Leashed || currentState == Interaction_Ranchable.State.Riding)
			{
				PlayerFarming playerFarming = ((Interaction)ranchable)._playerFarming;
				if (!(playerFarming == null) && !Slots.IsRemote(playerFarming))
				{
					__result = true;
					break;
				}
			}
		}
		return false;
	}

	private static bool OnlyLocalStateIs(ref bool result, StateMachine.State first, StateMachine.State second)
	{
		if (!MpSession.Active)
		{
			return false;
		}
		result = false;
		foreach (PlayerFarming player in PlayerFarming.players)
		{
			if (!(player == null) && !(player.state == null) && !Slots.IsRemote(player))
			{
				StateMachine.State cURRENT_STATE = player.state.CURRENT_STATE;
				if (cURRENT_STATE == first || cURRENT_STATE == second)
				{
					result = true;
					break;
				}
			}
		}
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(ChangeLocation), "OnTriggerEnter2D")]
	private static bool PuppetsDoNotChangeLocation(ChangeLocation __instance, Collider2D Collision)
	{
		if (IsPuppetCollider(Collision, "location trigger"))
		{
			return false;
		}
		if (MpSession.IsHost && MpSession.Connected && (BaseRoomSync.IsDoorImmune || DungeonSync.IsDoorImmune || MMTransition.IsPlaying))
		{
			return false;
		}
		if (!MpSession.IsClient || !MpSession.Connected || SceneSync.Replaying || Collision == null)
		{
			return true;
		}
		PlayerFarming component = Collision.GetComponent<PlayerFarming>();
		if (component == null || component != Slots.Local)
		{
			return true;
		}
		if (!__instance.Activated && !BaseRoomSync.IsDoorImmune && !DungeonSync.IsDoorImmune && !MMTransition.IsPlaying)
		{
			bool pingOnly = Plugin.GuestCanTriggerDoors != null && !Plugin.GuestCanTriggerDoors.Value;
			SceneSync.GuestRequestScene(0, __instance.Scene ?? "", (int)PlayerFarming.Location, __instance.transform.position, pingOnly);
			if (pingOnly && Time.unscaledTime >= _nextHostLeadsNotice)
			{
				_nextHostLeadsNotice = Time.unscaledTime + 3f;
				MpSession.Say("pinged host for " + (!string.IsNullOrEmpty(__instance.Scene) ? __instance.Scene : "location"));
			}
		}
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_BaseDungeonDoor), "OnTriggerEnter2D")]
	private static bool PuppetsDoNotEnterDungeonDoors(Interaction_BaseDungeonDoor __instance, Collider2D collision)
	{
		if (IsPuppetCollider(collision, "dungeon door"))
		{
			return false;
		}
		if (MpSession.IsHost && MpSession.Connected && (BaseRoomSync.IsDoorImmune || DungeonSync.IsDoorImmune || MMTransition.IsPlaying))
		{
			return false;
		}
		if (!MpSession.IsClient || !MpSession.Connected || SceneSync.Replaying || collision == null)
		{
			return true;
		}
		PlayerFarming component = collision.GetComponent<PlayerFarming>();
		if (component == null || component != Slots.Local)
		{
			return true;
		}
		if (__instance.Unlocked && !__instance.Used && !BaseRoomSync.IsDoorImmune && !MMTransition.IsPlaying)
		{
			bool pingOnly = Plugin.GuestCanTriggerDoors != null && !Plugin.GuestCanTriggerDoors.Value;
			SceneSync.GuestRequestScene(1, __instance.SceneName ?? "", (int)__instance.Location, __instance.transform.position, pingOnly);
			if (pingOnly && Time.unscaledTime >= _nextHostLeadsNotice)
			{
				_nextHostLeadsNotice = Time.unscaledTime + 3f;
				MpSession.Say("pinged host for crusade door");
			}
		}
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_TempleBossDoor), "OnTriggerEnter2D")]
	private static bool PuppetsDoNotEnterBossDoors(Interaction_TempleBossDoor __instance, Collider2D collision)
	{
		if (IsPuppetCollider(collision, "boss door"))
		{
			return false;
		}
		if (MpSession.IsHost && MpSession.Connected && (DungeonSync.IsDoorImmune || MMTransition.IsPlaying))
		{
			return false;
		}
		if (!MpSession.IsClient || !MpSession.Connected || SceneSync.Replaying || collision == null)
		{
			return true;
		}
		PlayerFarming component = collision.GetComponent<PlayerFarming>();
		if (component == null || component != Slots.Local)
		{
			return true;
		}
		if (__instance.Unlocked && !__instance.Used && !DungeonSync.IsDoorImmune && !MMTransition.IsPlaying)
		{
			bool pingOnly = Plugin.GuestCanTriggerDoors != null && !Plugin.GuestCanTriggerDoors.Value;
			SceneSync.GuestRequestScene(2, "Boss", (int)PlayerFarming.Location, __instance.transform.position, pingOnly);
			if (pingOnly && Time.unscaledTime >= _nextHostLeadsNotice)
			{
				_nextHostLeadsNotice = Time.unscaledTime + 3f;
				MpSession.Say("pinged host for boss door");
			}
		}
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Door), "OnTriggerEnter2D")]
	private static bool PuppetsDoNotUseDoors(Door __instance, Collider2D collision)
	{
		if (IsPuppetCollider(collision, "door"))
		{
			return false;
		}
		if (MpSession.IsHost && MpSession.Connected)
		{
			if (DungeonSync.IsDoorImmune || MMTransition.IsPlaying)
			{
				return false;
			}
			if (__instance.ConnectionType == GenerateRoom.ConnectionTypes.NextLayer)
			{
				if (Time.unscaledTime - MapSync.LastCancelAt < 1.5f)
				{
					MpLog.Info("exit door ignored right after the map was cancelled");
					return false;
				}
				if (MapSync.MapOpen || Time.unscaledTime - MapSync.LastShownAt < 1.5f)
				{
					MpLog.Info("exit door hit by " + ((collision != null) ? collision.name : "?") + " while the adventure map is already up; ignored");
					return false;
				}
			}
		}
		if (!MpSession.IsClient || !MpSession.Connected || DungeonSync.ReplayingRoom || collision == null)
		{
			return true;
		}
		GenerateRoom.ConnectionTypes connectionType = __instance.ConnectionType;
		if (connectionType == GenerateRoom.ConnectionTypes.False || connectionType == GenerateRoom.ConnectionTypes.Entrance || connectionType == GenerateRoom.ConnectionTypes.LeaderBoss)
		{
			return true;
		}
		PlayerFarming component = collision.GetComponent<PlayerFarming>();
		if (component == null || component != Slots.Local)
		{
			return true;
		}
		DungeonSync.GuestHitDoor(__instance);
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(EnterBuilding), "OnTriggerEnter2D")]
	private static bool BaseDoorIsHostLed(EnterBuilding __instance, Collider2D collision, ref bool __state)
	{
		__state = __instance._triggered;
		return BaseRoomSync.BeforeTrigger(__instance, collision);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(EnterBuilding), "OnTriggerEnter2D")]
	private static void HostWentThroughBaseDoor(EnterBuilding __instance, Collider2D collision, bool __state)
	{
		BaseRoomSync.HostTriggered(__instance, collision, __state);
	}

	private static bool IsPuppetCollider(Collider2D collider, string what)
	{
		if (collider == null)
		{
			return false;
		}
		PlayerFarming component = collider.GetComponent<PlayerFarming>();
		if (component == null || !Slots.IsRemote(component))
		{
			return false;
		}
		MpLog.Info("ignored a " + what + " hit by the remote player's puppet");
		return true;
	}
}
