using System;
using System.Collections.Generic;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Lamb.UI;
using MMTools;
using Newtonsoft.Json;
using UnityEngine;
using Item = InventoryItem.ITEM_TYPE;

namespace COTL_MP_Steam.Session;

// Only reachable from the loopback bridge in an isolated, unsavable test world.
internal static class GameplayProbe
{
	internal static string Run(string verb)
	{
		var local = Slots.Local;
		var data = DataManager.Instance;
		if (verb.StartsWith("SNOW_", StringComparison.Ordinal))
		{
			var altar = Interaction_DLCShrine.Instance;
			if (verb == "SNOW_SETUP" && MpSession.IsHost && data.MAJOR_DLC)
			{
				Inventory.AddItem(Item.MUSHROOM_SMALL, 5);
				InventorySync.MarkDirty();
				if (altar != null)
					local.GoToAndStop(altar.transform.position + Vector3.down, altar.gameObject, IdleOnEnd: true,
						DisableCollider: false, maxDuration: 8f, forceAstar: true);
				if (Follower.Followers.Count == 0)
					FollowerManager.CreateNewFollower(FollowerLocation.Base, local.transform.position + Vector3.right);
			}
			if (verb == "SNOW_OFFER" && MpSession.IsHost && altar != null && altar.isActiveAndEnabled && data.MAJOR_DLC &&
				data.YngyaOffering == 0 && !WoolhavenSync.Presenting)
				altar.OnInteract(local.state);
			if (verb == "SNOW_ADVANCE" && MpSession.IsHost && data.YngyaOffering == 1)
			{
				if (MMConversation.isPlaying)
					MMConversation.mmConversation?.HandleNextClicked();
				else
					foreach (var menu in UIMenuBase.ActiveMenus.ToArray())
						if (menu is Lamb.UI.BuildMenu.UIBuildMenuController build && !build.IsHiding) build.Hide();
			}
			return JsonConvert.SerializeObject(new { ok = true, stage = data.YngyaOffering, active = WoolhavenSync.Presenting,
				mushrooms = Inventory.GetItemQuantity(Item.MUSHROOM_SMALL), snow = WoolhavenSync.SnowEvents,
				weather = WeatherSystemController.Instance?.CurrentWeatherType.ToString(),
				strength = WeatherSystemController.Instance?.CurrentWeatherStrength.ToString(), dlc = data.MAJOR_DLC,
				near = altar != null && !local.GoToAndStopping && Vector2.Distance(local.transform.position, altar.transform.position) < 2f,
				altar = altar != null && altar.isActiveAndEnabled, talk = MMConversation.isPlaying,
				blocked = LetterBox.IsPlaying || MMConversation.isPlaying || UIMenuBase.ActiveMenus.Count > 0,
				decor = data.UnlockedStructures.Contains(Interaction_DLCShrine.Decorations[0]), state = local.state.CURRENT_STATE.ToString() });
		}
		if (verb == "COOP_STATUE" && MpSession.IsHost && PlayerFarming.Location == FollowerLocation.Base)
		{
			var info = StructuresData.GetInfoByType(StructureBrain.TYPES.OFFERING_STATUE, 0);
			info.IgnoreGrid = true;
			info.Inventory.Add(new InventoryItem(Item.CRYSTAL, 3));
			StructureManager.BuildStructure(FollowerLocation.Base, info, Slots.Remote.transform.position + Vector3.up,
				Vector2Int.one, animateIn: false);
		}

		var shrine = Interaction_OfferingShrine.Shrines.Find(s => s != null && s.Structure?.Brain != null);
		if (verb == "COOP_COLLECT" && MpSession.IsClient && shrine != null)
		{
			shrine.OnInteract(local.state);
			shrine.OnInteract(local.state);
		}
		if (verb == "COOP_SHORE" && MpSession.IsHost && !MMTransition.IsPlaying)
		{
			// This test exercises repeatable fishing, after the fisherman's introductory quest.
			data.RatooFishingProgress = 2;
			MMTransition.Play(MMTransition.TransitionType.ChangeSceneAutoResume, MMTransition.Effect.BlackFade,
				"Hub-Shore", 0.5f, "", null);
		}

		var spot = Interaction_Fishing.Instance;
		int index = PlayerFarming.players.IndexOf(local);
		bool ready = !MMTransition.IsPlaying && !SceneSync.HasPending && spot != null && spot.isActiveAndEnabled && spot.FishingSpot != null && index >= 0 && index < 2;
		var state = ready ? spot.States[index] : StateMachine.State.InActive;
		if (verb == "COOP_WALK" && ready && MpSession.IsClient)
			local.GoToAndStop(spot.transform.position, spot.gameObject, true, false, null, 8f, forcePositionOnTimeout: true, forceAstar: true);
		if (verb == "COOP_REEL_HOLD" && ready && MpSession.IsClient && state == StateMachine.State.Attacking)
			spot.ReeledAmount[index] = 0.6f;
		if (verb == "COOP_FISH" && ready && MpSession.IsClient)
		{
			if (state == StateMachine.State.Idle)
				spot.OnInteract(local.state);
			else if (state == StateMachine.State.Aiming)
				AccessTools.Method(typeof(Interaction_Fishing), "CastLine").Invoke(spot, new object[] { index });
			else if (state == StateMachine.State.Reeling)
			{
				var fish = (Fishable)AccessTools.Method(typeof(Interaction_Fishing), "SpawnFish",
					new[] { typeof(Interaction_Fishing.FishType), typeof(bool) }).Invoke(spot, new object[] {
						new Interaction_Fishing.FishType { Type = Item.FISH_BIG, Quantity = 2, Scale = Vector2.one }, false });
				spot.FishOn(index, fish);
			}
			else if (state == StateMachine.State.Attacking)
				spot.ReeledAmount[index] = 1.1f;
		}
		return JsonConvert.SerializeObject(new { ok = true, location = PlayerFarming.Location.ToString(),
			stock = shrine?.StructureInfo?.Inventory?.Count ?? -1, full = shrine != null && shrine.FullObject.activeSelf,
			crystals = Inventory.GetItemQuantity(Item.CRYSTAL), ready, fishing = state.ToString(),
			fishingActive = FishingCatchSync.IsLocalFishing, letterbox = LetterBox.IsPlaying,
			activate = ready ? spot.ActivateDistance : 0f,
			spot = ready ? new[] { spot.transform.position.x, spot.transform.position.y } : null,
			distance = ready ? Vector2.Distance(spot.transform.position, local.transform.position) : -1f,
			standing = local.state.CURRENT_STATE == StateMachine.State.Idle && !local.GoToAndStopping,
			fish = Inventory.GetItemQuantity(Item.FISH_BIG), total = data.FishCaughtTotal });
	}
}
