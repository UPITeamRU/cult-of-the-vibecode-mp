using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.UI;
using HarmonyLib;
using Lamb.UI;
using MMBiomeGeneration;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class InteractSync
{
	internal enum GuestActionOp : byte
	{
		FarmPlant = 1,
		FarmFertilize = 2,
		KitchenQueue = 3,
		KitchenUnqueue = 4,
		KitchenCook = 5,
		RefineryQueue = 6,
		RefineryUnqueue = 7,
		PrisonImprison = 8,
		PrisonRelease = 9,
		PrisonReeducate = 10,
		CryptWithdraw = 11,
		DemonSummon = 12,
		MissionarySend = 13,
		LogisticsCommit = 14,
		TailorQueue = 15,
		TailorUnqueue = 16,
		TailorCook = 17,
		TailorAssign = 18,
		TraitManipulate = 19,
		MatingStart = 20,
		RanchDeposit = 21,
		RanchMate = 22,
		RanchSacrifice = 23,
		ReapSouls = 24,
		BuyShopItem = 25,
		TraderBuy = 26,
		TraderSell = 27,
		SeedShopBuy = 28,
		GofernonBuy = 29,
		WoolShrineDeposit = 30,
		FlowerPotDeposit = 31,
		FishermanGive = 32,
		DirectHostAction = 33,
		HostPingNotice = 34,
		// 35 was a separate catch notification. FishingCatch now includes the rewards.
		PickupLoot = 36,
		RepairStructure = 37,
		ExtinguishStructure = 38,
		CollectResources = 39,
		PickBerries = 40
	}

	private const float MatchRadius = 2.5f;

	private const float ArriveDistance = 1.25f;

	private const float WalkStartWindow = 5f;

	internal static bool Replaying;

	private static ushort _nextActionReqId;

	private static readonly HashSet<string> Relayed = new HashSet<string>
	{
		"Interaction_Chest", "Interaction_ChestBossRoom", "Interaction_PickUpLoot", "Interaction_RedHeart", "Interaction_BlueHeart", "Interaction_BlackHeart", "Interaction_FireHeart", "Interaction_IceHeart", "Interaction_PermanentHeart", "Interaction_MonsterHeart",
		"Interaction_MonsterHeartPickUp", "Interaction_FollowerSpawn", "Interaction_FollowerSpawnWarriorTrio", "Interaction_AwaitRecruit", "Interaction_WorshipperPickUp", "Interaction_DungeonKey", "Interaction_KeyPiece", "Interaction_KeyPieceDungeon",
		"Interaction_JalalasBag", "Interaction_Berries", "Interaction_Woodcutting", "Interaction_WoodcuttingRubble", "Interaction_DigUpStump", "Interaction_Weed", "Interaction_DivineCrystal", "Interaction_SpecialWool", "Interaction_PlayerClearRubble", "Interaction_Bonfire",
		"Interaction_DungeonStronger", "Interaction_HealingStatue", "Interaction_DungeonChallenge", "Interaction_BaseDungeonDoor", "FarmPlot", "Interaction_LockedDoor", "Interaction_WolfDoor", "Interaction_NextFloor", "Interaction_RacingGate",
		"Interaction_PuzzleItem", "Interaction_BuyItem", "Interaction_DevotionShop", "Interaction_IndulgenceShop", "DLCRebuildableShop", "Interaction_Well", "Interaction_DonationBox", "Interaction_LighthouseBurner", "Interaction_WeatherEventShrine"
	};

	/// <summary>
	/// Direct non-menu actions executed authoritatively on Host (RNG/loot/unlocks/event gifts).
	/// </summary>
	private static readonly HashSet<string> HostOwned = new HashSet<string>
	{
		"Interaction_ConsumeFollower",
		"Interaction_EventGift",
		"Interaction_WoolyShack",
		"Interaction_CoinGamble",
		"Interaction_GambleStatue",
		"FollowerSkinShop",
		"FollowerOutfitShop"
	};

	private static readonly HashSet<string> HostReplaysOnGuest = new HashSet<string> { "Interaction_FollowerInSpiderWeb", "Interaction_FollowerInSpiderWebDailyShop" };

	/// <summary>
	/// Tier A buildings enabled for Guest when [Gameplay] GuestCanUseBaseMenus = true via Host-Proxy GuestAction.
	/// </summary>
	private static readonly Dictionary<string, string> TierABuildings = new Dictionary<string, string>
	{
		["Interaction_DemonSummoner"] = "demon summoner",
		["Interaction_ReapSouls"] = "soul reaper",
		["Interaction_Tailor"] = "tailor",
		["Interaction_TraitManipulator"] = "trait manipulator",
		["Interaction_MatingTent"] = "mating tent",
		["Interaction_Ranch"] = "ranch",
		["Interaction_RanchHutch"] = "ranch hutch",
		["Interaction_RanchChoppingBlock"] = "ranch chopping block",
		["Interaction_Missionaries"] = "missionaries",
		["Interaction_LogisticsBuilding"] = "logistics",
		["Interaction_Kitchen"] = "kitchen",
		["Interaction_FollowerKitchen"] = "kitchen",
		["Interaction_Cauldron"] = "cooking fire",
		["Interaction_Refinery"] = "refinery",
		["Interaction_Prison"] = "prison",
		["Interaction_Crypt"] = "crypt",
		["Interaction_DwellingAssign"] = "dwellings"
	};

	/// <summary>
	/// Tier A shops enabled for Guest when [Gameplay] GuestCanUseBaseMenus = true via Host-Proxy GuestAction.
	/// </summary>
	private static readonly HashSet<string> TierAShops = new HashSet<string>
	{
		"Interaction_Trader",
		"Interaction_SeedShop",
		"Interaction_GofernonRotburn",
		"Interaction_WoolShrine",
		"Interaction_FlowerPotWoolhaven",
		"Interaction_FishermanRatoo"
	};

	/// <summary>
	/// Tier B host-confirmed milestones / progression shrines: keep Host-led to prevent global cutscene/story forks,
	/// and send a polite notification toast to Host when Guest interacts.
	/// </summary>
	private static readonly Dictionary<string, string> TierBHostConfirmed = new Dictionary<string, string>
	{
		["Interaction_CorruptedMonolith"] = "Corrupted Monolith",
		["Interaction_JobBoard"] = "Job Board",
		["Interaction_MysticShop"] = "Mystic Shop",
		["RatauHomeShop"] = "Ratau's Shop",
		["Interaction_PurchasableFleece"] = "Fleece Shrine",
		["Interaction_GhostVendor"] = "Ghost Vendor",
		["Interaction_BlacksmithNPC"] = "Blacksmith",
		["Interaction_DragonEgg"] = "Dragon Egg",
		["Interaction_PurchaseLand"] = "Land Expansion",
		["Interaction_DLCShrine"] = "Woolhaven Shrine",
		["Interaction_DLCYngyaShrine"] = "Yngya Shrine",
		["Interaction_TempleBossRitual"] = "Boss Ritual",
		["Interaction_DeathCatRitual"] = "Death Cat Ritual"
	};

	private const float ResendInventoryAfterReplaySeconds = 2f;

	private static readonly HashSet<string> HostBroadcast = new HashSet<string> { "Interaction_TempleBossDoor", "Interaction_BaseDungeonDoor", "Interaction_LockedDoor", "Interaction_WolfDoor", "Interaction_NextFloor", "Interaction_RacingGate", "Interaction_PuzzleItem" };

	private static readonly HashSet<string> GuestRefused = new HashSet<string> { "Interaction_TempleBossRitual", "Interaction_DeathCatRitual" };

	private static float _nextRefusedNotice;

	private static int _localInteractionFrame = -1;

	public static bool InLocalInteraction => _localInteractionFrame == Time.frameCount;

	public static bool GuestMenusAllowed => Plugin.GuestCanUseBaseMenus == null || Plugin.GuestCanUseBaseMenus.Value;

	public static void LocalInteractionStarted(StateMachine state)
	{
		PlayerFarming local = Slots.Local;
		if (!Replaying && !(local == null) && !(state == null) && !(state.gameObject != local.gameObject))
		{
			_localInteractionFrame = Time.frameCount;
		}
	}

	public static void LocalInteractionEnded()
	{
		_localInteractionFrame = -1;
	}

	public static bool IsGuestRefused(string typeName)
	{
		return GuestRefused.Contains(typeName);
	}

	public static bool IsRelayed(Interaction interaction)
	{
		if (interaction != null)
		{
			return Listed(Relayed, interaction.GetType());
		}
		return false;
	}

	private static bool Listed(HashSet<string> list, Type type)
	{
		Type type2 = type;
		while (type2 != null && type2 != typeof(Interaction))
		{
			if (list.Contains(type2.Name))
			{
				return true;
			}
			type2 = type2.BaseType;
		}
		return false;
	}

	private static bool LookupDict(Dictionary<string, string> dict, Type type, out string label)
	{
		Type type2 = type;
		while (type2 != null && type2 != typeof(Interaction))
		{
			if (dict.TryGetValue(type2.Name, out label))
			{
				return true;
			}
			type2 = type2.BaseType;
		}
		label = null;
		return false;
	}

	public static void Register()
	{
		MpSession.Register(MsgId.InteractRequest, OnRequest);
		MpSession.Register(MsgId.InteractReplay, OnReplay);
		MpSession.Register(MsgId.GuestAction, OnGuestAction);
		MpSession.Register(MsgId.GuestActionResult, OnGuestActionResult);
		MpSession.OnTick += ResourceChestSync.Tick;
		BerrySync.Register();
		MpSession.OnStopped += ResourceChestSync.Reset;
		MpSession.OnPeerLeft += ResourceChestSync.Forget;
		MpSession.OnStopped += () =>
		{
			_nextActionReqId = 0;
		};
	}

	public static void HostInteracted(Interaction interaction, StateMachine state)
	{
		if (!MpSession.IsHost || !MpSession.Connected || Replaying || interaction == null)
		{
			return;
		}
		string typeName = interaction.GetType().Name;
		if (Listed(HostBroadcast, interaction.GetType()) && WorthSending(interaction))
		{
			Vector3 position = interaction.transform.position;
			MpSession.Send(MsgId.InteractReplay, (NetWriter w) =>
			{
				w.WriteString(typeName);
				w.WriteVector3(position);
			}, reliable: true);
			MpLog.Info("told " + MpSession.PeerName + " to replay " + typeName);
		}
	}

	private static void OnReplay(NetReader reader)
	{
		string text = reader.ReadString();
		Vector3 vector = reader.ReadVector3();
		if (!MpSession.IsClient)
		{
			return;
		}
		PlayerFarming playerFarming = Slots.Remote ?? Slots.Local;
		if (playerFarming == null || playerFarming.state == null)
		{
			return;
		}
		Interaction interaction = Find(text, vector);
		if (interaction == null)
		{
			MpLog.Info($"no {text} near {vector} to replay from the host");
			return;
		}
		Replaying = true;
		try
		{
			Refresh(interaction);
			PrepareReplay(interaction);
			interaction.OnInteract(playerFarming.state);
			MpLog.Info("replayed the host's " + text);
		}
		catch (Exception ex)
		{
			MpLog.Warn("replaying the host's " + text + ": " + ex.Message);
		}
		finally
		{
			Replaying = false;
		}
		FinishWalk(interaction, playerFarming);
	}

	private static void Refresh(Interaction interaction)
	{
		try
		{
			interaction.GetLabel();
		}
		catch (Exception ex)
		{
			MpLog.Warn("refreshing " + interaction.GetType().Name + " before replaying it: " + ex.Message);
		}
	}

	private static void FinishWalk(Interaction interaction, PlayerFarming actor)
	{
		if ((Listed(HostBroadcast, interaction.GetType()) || interaction == MiniBossSync.RewardFollower) &&
			actor != null && NetRunner.Instance != null)
		{
			NetRunner.Instance.StartCoroutine(WalkRoutine(interaction.GetType().Name, actor));
		}
	}

	private static IEnumerator WalkRoutine(string typeName, PlayerFarming actor)
	{
		float waiting = Time.unscaledTime;
		while (actor != null && !actor.GoToAndStopping)
		{
			if (Time.unscaledTime - waiting > 5f)
			{
				yield break;
			}
			yield return null;
		}
		float started = Time.unscaledTime;
		while (actor != null && actor.GoToAndStopping)
		{
			Vector3 forcePositionOnTimeoutTarget = actor.forcePositionOnTimeoutTarget;
			if ((actor.transform.position - forcePositionOnTimeoutTarget).sqrMagnitude < 1.5625f || Time.unscaledTime - started > actor.maxDuration)
			{
				actor.EndGoToAndStop();
				MpLog.Info("walked the mirrored player to the end of " + typeName + "'s path so the ritual could carry on");
				break;
			}
			yield return null;
		}
	}

	private static void Refuse(string typeName, string notice)
	{
		if (!(Time.unscaledTime < _nextRefusedNotice))
		{
			_nextRefusedNotice = Time.unscaledTime + 3f;
			MpSession.Say(notice);
			MpLog.Info("refused " + typeName + " on the guest: " + notice);
		}
	}

	public static void NotifyHostOfTierB(string label, Vector3 pos)
	{
		if (!MpSession.IsClient || !MpSession.Connected)
		{
			return;
		}
		if (Time.unscaledTime < _nextRefusedNotice)
		{
			return;
		}
		_nextRefusedNotice = Time.unscaledTime + 3f;
		MpSession.Say($"{MpSession.PeerName} leads the {label} (notified them)");
		SendGuestAction(GuestActionOp.HostPingNotice, -1, StructureBrain.TYPES.NONE, pos, 0, 0, 0, label);
	}

	internal static bool FarmNeedsMenu(FarmPlot plot)
	{
		Structures_FarmerPlot structureBrain = plot.StructureBrain;
		if (structureBrain == null || structureBrain.IsGroundFrozen)
		{
			return false;
		}
		if (structureBrain.CanPlantSeed() && plot.ToDeposit.Count <= 0)
		{
			return true;
		}
		if (structureBrain.CanWater() && !plot._isWateringActivated)
		{
			return false;
		}
		if (!structureBrain.CanFertilize())
		{
			return false;
		}
		int itemQuantity = Inventory.GetItemQuantity(39);
		int num = Inventory.GetItemQuantity(144) + Inventory.GetItemQuantity(142) + Inventory.GetItemQuantity(143) + Inventory.GetItemQuantity(162) + Inventory.GetItemQuantity(187);
		if (itemQuantity + num > 0)
		{
			if (itemQuantity > 0)
			{
				return num > 0;
			}
			return true;
		}
		return false;
	}

	private static bool WorthSending(Interaction interaction)
	{
		if (interaction is Interaction_LockedDoor interaction_LockedDoor)
		{
			return interaction_LockedDoor.Activated;
		}
		if (interaction is Interaction_PuzzleItem interaction_PuzzleItem)
		{
			return interaction_PuzzleItem.Type == Interaction_PuzzleItem.PuzzleItemType.Switch;
		}
		return true;
	}

	private static void PrepareReplay(Interaction interaction)
	{
		if (interaction is Interaction_LockedDoor && BiomeGenerator.Instance != null)
		{
			BiomeGenerator.Instance.HasKey = true;
		}
	}

	internal static Interaction Find(string typeName, Vector3 position, float maxRadius = MatchRadius)
	{
		Interaction result = null;
		float num = maxRadius * maxRadius;
		Interaction[] array = UnityEngine.Object.FindObjectsOfType<Interaction>();
		foreach (Interaction interaction in array)
		{
			if (interaction == null || !interaction.isActiveAndEnabled)
			{
				continue;
			}
			if (!string.IsNullOrEmpty(typeName) && interaction.GetType().Name != typeName)
			{
				continue;
			}
			float sqrMagnitude = (interaction.transform.position - position).sqrMagnitude;
			if (sqrMagnitude < num)
			{
				result = interaction;
				num = sqrMagnitude;
			}
		}
		return result;
	}

	internal static T FindNearest<T>(Vector3 position, float maxRadius = 4f) where T : Component
	{
		T result = null;
		float bestSq = maxRadius * maxRadius;
		T[] all = UnityEngine.Object.FindObjectsOfType<T>();
		foreach (T item in all)
		{
			if (item == null || !item.gameObject.activeInHierarchy)
			{
				continue;
			}
			float sq = (item.transform.position - position).sqrMagnitude;
			if (sq < bestSq)
			{
				bestSq = sq;
				result = item;
			}
		}
		return result;
	}

	private const string BossRecruitRequest = "@miniboss/recruit";

	public static bool GuestBeforeInteract(Interaction interaction, StateMachine state)
	{
		if (MpSession.Connected && ResourceChestSync.Handles(interaction))
		{
			if (Replaying || state == null || Slots.IsRemoteGameObject(state.gameObject))
				return false;
			if (MpSession.IsClient)
			{
				ResourceChestSync.Begin(interaction);
				return false;
			}
		}
		if (!MpSession.IsClient || !MpSession.Connected || Replaying || interaction == null)
		{
			return true;
		}
		string name = interaction.GetType().Name;
		PlayerFarming local = Slots.Local;
		if (local == null || state == null || state.gameObject != local.gameObject)
		{
			return true;
		}
		if (interaction is Interaction_FollowerSpawn && interaction == MiniBossSync.RewardFollower)
		{
			// Only the host runs ConvertFollower. Its completion will release
			// the guest's reward coroutine, even if the host interacted first.
			MpSession.Send(MsgId.InteractRequest, w =>
			{
				w.WriteString(BossRecruitRequest);
				w.WriteVector3(interaction.transform.position);
				w.WriteUInt(MpSession.RoomEpoch);
			}, reliable: true);
			return false;
		}

		// Tier B host-confirmed milestones / story shrines / boss rituals: polite ping to Host
		if (LookupDict(TierBHostConfirmed, interaction.GetType(), out string tierBLabel))
		{
			NotifyHostOfTierB(tierBLabel, interaction.transform.position);
			return false;
		}

		// Tier A buildings: allow when GuestCanUseBaseMenus = true (commit hooks proxy via MsgId.GuestAction!)
		if (LookupDict(TierABuildings, interaction.GetType(), out string buildingLabel))
		{
			if (!GuestMenusAllowed)
			{
				Refuse(name, "the host runs the " + buildingLabel + " (enable GuestCanUseBaseMenus in config)");
				return false;
			}
			return true;
		}

		// FarmPlot: allow planting/fertilizing pickers when GuestCanUseBaseMenus = true!
		if (interaction is FarmPlot plot && FarmNeedsMenu(plot))
		{
			if (!GuestMenusAllowed)
			{
				Refuse(name, "the host picks seeds and fertiliser (enable GuestCanUseBaseMenus in config)");
				return false;
			}
			return true;
		}

		// Tier A shops: allow when GuestCanUseBaseMenus = true!
		if (Listed(TierAShops, interaction.GetType()))
		{
			if (!GuestMenusAllowed)
			{
				Refuse(name, MpSession.PeerName + " does the shopping here (enable GuestCanUseBaseMenus in config)");
				return false;
			}
			// Gofernon intro conversation stays host-led if progress == 0
			if (interaction is Interaction_GofernonRotburn && DataManager.Instance != null && DataManager.Instance.GofernonRotburnProgress == 0)
			{
				NotifyHostOfTierB("Gofernon intro", interaction.transform.position);
				return false;
			}
			return true;
		}

		// Interaction_BuyItem: enable ALL 3 (normal items, decorations, and tarot cards!) via Host-Proxy
		if (interaction is Interaction_BuyItem buyItem && buyItem.itemForSale != null && (buyItem.itemForSale.Decoration || buyItem.itemForSale.TarotCard))
		{
			if (!GuestMenusAllowed)
			{
				Refuse(name, MpSession.PeerName + " buys decorations and tarot here (enable GuestCanUseBaseMenus in config)");
				return false;
			}
			if (buyItem.Activated || Inventory.GetItemQuantity((int)buyItem.itemForSale.costType) < buyItem.GetCost())
			{
				return true; // let vanilla play cantAfford / shake feedback locally
			}
			SendGuestAction(GuestActionOp.BuyShopItem, -1, StructureBrain.TYPES.NONE, buyItem.transform.position,
				buyItem.itemForSale.Decoration ? 1 : 2,
				buyItem.itemForSale.Decoration ? (int)buyItem.itemForSale.decorationToBuy : (int)buyItem.itemForSale.Card,
				(int)buyItem.itemForSale.costType,
				buyItem.GetCost().ToString());
			return false;
		}

		if (Listed(HostReplaysOnGuest, interaction.GetType()))
		{
			Send(name, interaction.transform.position);
			MpSession.Say(MpSession.PeerName + "'s game makes this purchase for you");
			return false;
		}

		// Direct host-owned actions (EventGift, WoolyShack, CoinGamble, GambleStatue, FollowerSkinShop, FollowerOutfitShop, ConsumeFollower)
		if (Listed(HostOwned, interaction.GetType()))
		{
			if (!GuestMenusAllowed && name != "Interaction_ConsumeFollower")
			{
				Refuse(name, MpSession.PeerName + " handles this (enable GuestCanUseBaseMenus in config)");
				return false;
			}
			SendGuestAction(GuestActionOp.DirectHostAction, -1, StructureBrain.TYPES.NONE, interaction.transform.position, 0, 0, 0, name);
			return false;
		}

		return true;
	}

	public static void GuestInteracted(Interaction interaction, StateMachine state)
	{
		if (!MpSession.IsClient || !MpSession.Connected || Replaying || interaction == null)
		{
			return;
		}
		string name = interaction.GetType().Name;
		if (interaction is Interaction_Berries && PlayerFarming.Location == FollowerLocation.Base)
			return; // BerryRummage forwards actual work, including early release.
		if (interaction is FarmPlot plot)
		{
			// Seed planting & fertilizing (both menu and single-poop direct) are proxied via GuestAction hooks;
			// only relay raw OnInteract for watering or shooing a bird.
			if (!plot._isWateringActivated && (plot.StructureBrain == null || plot.StructureBrain.Data == null || !plot.StructureBrain.Data.HasBird))
			{
				return;
			}
		}
		if (Listed(Relayed, interaction.GetType()) && WorthSending(interaction))
		{
			PlayerFarming local = Slots.Local;
			if (!(local == null) && !(state == null) && !(state.gameObject != local.gameObject))
			{
				Send(name, interaction.transform.position);
			}
		}
	}

	private static void Send(string typeName, Vector3 position)
	{
		MpSession.Send(MsgId.InteractRequest, (NetWriter w) =>
		{
			w.WriteString(typeName);
			w.WriteVector3(position);
		}, reliable: true);
	}

	private static void OnRequest(NetReader reader)
	{
		string text = reader.ReadString();
		Vector3 vector = reader.ReadVector3();
		if (!MpSession.IsHost)
		{
			return;
		}
		Interaction interaction;
		if (text == BossRecruitRequest)
		{
			var follower = MiniBossSync.RewardFollower;
			if (reader.ReadUInt() != MpSession.RoomEpoch || follower == null || follower.Activated ||
				!follower.isActiveAndEnabled || !follower.Interactable || Slots.Remote == null ||
				!(Vector2.Distance(Slots.Remote.transform.position, follower.transform.position) <= 6f))
				return;
			interaction = follower;
		}
		else
			interaction = Find(text, vector);
		if (interaction == null)
		{
			MpLog.Info($"no {text} near {vector} to replay for the guest");
			return;
		}
		bool flag = Listed(HostOwned, interaction.GetType());
		if (ResourceChestSync.Handles(interaction) || (interaction is Interaction_Berries && PlayerFarming.Location == FollowerLocation.Base))
			return;
		PlayerFarming playerFarming = (flag ? Slots.Local : Slots.Remote);
		if (playerFarming == null || playerFarming.state == null)
		{
			return;
		}
		if (interaction is FarmPlot plot && FarmNeedsMenu(plot))
		{
			return;
		}
		if (Listed(HostReplaysOnGuest, interaction.GetType()) && !interaction.Interactable)
		{
			MpLog.Info($"{text} at {vector} is busy here; {MpSession.PeerName}'s request skipped");
			return;
		}
		int count = UIMenuBase.ActiveMenus.Count;
		Replaying = true;
		try
		{
			Refresh(interaction);
			PrepareReplay(interaction);
			interaction.OnInteract(playerFarming.state);
		}
		catch (Exception ex)
		{
			MpLog.Warn("replaying " + text + ": " + ex.Message);
		}
		finally
		{
			Replaying = false;
		}
		FinishWalk(interaction, playerFarming);
		InventorySync.ResendSoon(2f);
		if (!flag && UIMenuBase.ActiveMenus.Count > count)
		{
			MpLog.Info(text + " opened a menu on the host while replaying the guest");
		}
	}

	// =========================================================================
	// BUG-09: Host-Proxy GuestAction (MsgId 160) / GuestActionResult (MsgId 161)
	// =========================================================================

	internal static ushort SendGuestAction(GuestActionOp op, int structureId, StructureBrain.TYPES structureType, Vector3 position, int arg0 = 0, int arg1 = 0, int arg2 = 0, string strArg = "")
	{
		if (!MpSession.IsClient || !MpSession.Connected)
		{
			return 0;
		}
		ushort reqId = ++_nextActionReqId;
		int wireType = ApiParity.ToWire(typeof(StructureBrain.TYPES).Name, (int)structureType);
		string safeStr = strArg ?? "";
		MpSession.Send(MsgId.GuestAction, (NetWriter w) =>
		{
			w.WriteUShort(reqId);
			w.WriteByte((byte)op);
			w.WriteInt(structureId);
			w.WriteInt(wireType);
			w.WriteVector3(position);
			w.WriteInt(arg0);
			w.WriteInt(arg1);
			w.WriteInt(arg2);
			w.WriteString(safeStr);
		}, reliable: true);
		return reqId;
	}

	private static void SendActionResult(ushort reqId, GuestActionOp op, bool accepted, string reason = "", int extra0 = 0, int extra1 = 0, Vector3 pos = default, RemotePeer recipient = null)
	{
		if (!MpSession.IsHost || !MpSession.Connected)
		{
			return;
		}
		string safeReason = reason ?? "";
		void Write(NetWriter w)
		{
			w.WriteUShort(reqId);
			w.WriteByte((byte)op);
			w.WriteBool(accepted);
			w.WriteString(safeReason);
			w.WriteInt(extra0);
			w.WriteInt(extra1);
			w.WriteVector3(pos);
		}
		if (recipient != null) MpSession.SendTo(recipient, MsgId.GuestActionResult, Write, reliable: true);
		else MpSession.Send(MsgId.GuestActionResult, Write, reliable: true);
	}

	private static void OnGuestActionResult(NetReader reader)
	{
		ushort reqId = reader.ReadUShort();
		GuestActionOp op = (GuestActionOp)reader.ReadByte();
		bool accepted = reader.ReadBool();
		string reason = reader.ReadString();
		int extra0 = reader.ReadInt();
		int extra1 = reader.ReadInt();
		Vector3 pos = reader.ReadVector3();
		if (!MpSession.IsClient)
		{
			return;
		}
		if (op == GuestActionOp.CollectResources)
		{
			ResourceChestSync.OnResult(reqId, accepted, extra0, extra1);
			return;
		}
		if (op == GuestActionOp.PickBerries)
		{
			BerrySync.Refused(extra0, pos, extra1);
			return;
		}
		if (!accepted)
		{
			if (!string.IsNullOrEmpty(reason))
			{
				Toasts.Show(Tone.Warn, "!", reason);
			}
			MpLog.Info($"host declined guest action {op} #{reqId}: {reason}");
			return;
		}

		// Post-commit local visual/player-only rewards on Guest
		if (op == GuestActionOp.BuyShopItem)
		{
			Interaction_BuyItem buyItem = FindNearest<Interaction_BuyItem>(pos, 4f);
			if (extra0 == 2) // TarotCard purchased by Guest
			{
				PlayerFarming local = Slots.Local;
				if (local != null)
				{
					TarotCards.Card card = (TarotCards.Card)extra1;
					TarotCards.TarotCard tarot = new TarotCards.TarotCard(card, 0);
					TrinketManager.AddTrinket(tarot, local);
					try
					{
						UITrinketCards.Play(tarot, null);
					}
					catch
					{
					}
				}
				if (buyItem != null)
				{
					buyItem.Activated = true;
					UnityEngine.Object.Destroy(buyItem.gameObject);
				}
			}
			else if (extra0 == 1 && buyItem != null) // Decoration purchased by Guest
			{
				buyItem.Activated = true;
				buyItem.gameObject.SetActive(false);
				Toasts.Show(Tone.Ok, "+", $"Unlocked {StructuresData.LocalizedName((StructureBrain.TYPES)extra1)}");
			}
		}
	}

	private static void OnGuestAction(RemotePeer peer, NetReader reader)
	{
		ushort reqId = reader.ReadUShort();
		GuestActionOp op = (GuestActionOp)reader.ReadByte();
		int structureId = reader.ReadInt();
		StructureBrain.TYPES structureType = (StructureBrain.TYPES)ApiParity.FromWire(typeof(StructureBrain.TYPES).Name, reader.ReadInt());
		Vector3 pos = reader.ReadVector3();
		int arg0 = reader.ReadInt();
		int arg1 = reader.ReadInt();
		int arg2 = reader.ReadInt();
		string strArg = reader.ReadString();

		if (!MpSession.IsHost || !MpSession.Connected)
		{
			return;
		}

		if (op == GuestActionOp.HostPingNotice)
		{
			Toasts.Show(Tone.Info, "!", $"{MpSession.PeerName} wants to use {strArg}");
			MpLog.Info($"guest pinged host for {strArg} at {pos}");
			return;
		}

		if (!GuestMenusAllowed && op != GuestActionOp.PickBerries && op != GuestActionOp.CollectResources && op != GuestActionOp.DirectHostAction && op != GuestActionOp.PickupLoot && op != GuestActionOp.RepairStructure && op != GuestActionOp.ExtinguishStructure)
		{
			SendActionResult(reqId, op, accepted: false, "Host disabled guest base menus");
			return;
		}

		Replaying = true;
		try
		{
			HandleGuestActionOnHost(peer, reqId, op, structureId, structureType, pos, arg0, arg1, arg2, strArg);
		}
		catch (Exception ex)
		{
			MpLog.Warn($"handling guest action {op} #{reqId}: {ex.Message}");
			SendActionResult(reqId, op, accepted: false, "Action failed on host", recipient: peer);
		}
		finally
		{
			Replaying = false;
		}
	}

	private static void HandleGuestActionOnHost(RemotePeer peer, ushort reqId, GuestActionOp op, int structureId, StructureBrain.TYPES structureType, Vector3 pos, int arg0, int arg1, int arg2, string strArg)
	{
		switch (op)
		{
		case GuestActionOp.CollectResources:
		{
			bool paid = ResourceChestSync.Collect(peer, structureId, structureType, pos, (uint)arg0, (uint)arg1, arg2 != 0, out int item, out int count);
			SendActionResult(reqId, op, paid, "", item, count, recipient: peer);
			return;
		}
		case GuestActionOp.PickBerries:
		{
			if (!BerrySync.Harvest(structureId, structureType, pos, (uint)arg0, (uint)arg1, arg2))
				SendActionResult(reqId, op, false, "", structureId, arg2, pos);
			return;
		}
		case GuestActionOp.FarmPlant:
		{
			InventoryItem.ITEM_TYPE seed = (InventoryItem.ITEM_TYPE)arg0;
			FarmPlot plot = FarmSync.Find(structureId, pos);
			Structures_FarmerPlot brain = plot?.StructureBrain;
			FarmSync.PushSoon(brain);
			InventorySync.ResendSoon(0f);
			if (brain == null || structureType != brain.Data.Type || PlayerFarming.Location != FollowerLocation.Base ||
				(uint)arg1 != MpSession.RoomEpoch ||
				(!InventoryItem.AllSeeds.Contains(seed) && seed != InventoryItem.ITEM_TYPE.SEED_SOZO))
			{
				SendActionResult(reqId, op, false, "Plot or seed unavailable");
				return;
			}
			if (brain.HasPlantedSeed())
			{
				bool same = brain.GetPlantedSeed().type == arg0;
				SendActionResult(reqId, op, same, same ? "" : "Plot already occupied");
				return;
			}
			if (!brain.CanPlantSeed())
			{
				SendActionResult(reqId, op, false, "Ground is frozen");
				return;
			}
			if (Inventory.GetItemQuantity((int)seed) <= 0)
			{
				SendActionResult(reqId, op, false, "Not enough seeds");
				return;
			}
			brain.PlantSeed(seed);
			Inventory.ChangeItemQuantity((int)seed, -1);
			ObjectiveManager.CompleteCustomObjective(Objectives.CustomQuestTypes.PlantCrops);
			plot.UpdateCropImage();
			plot.HasChanged = true;
			InventorySync.MarkDirty();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.FarmFertilize:
		{
			InventoryItem.ITEM_TYPE fert = (InventoryItem.ITEM_TYPE)arg0;
			FarmPlot plot = FarmSync.Find(structureId, pos);
			Structures_FarmerPlot brain = plot?.StructureBrain;
			FarmSync.PushSoon(brain);
			if (brain == null || structureType != brain.Data.Type || PlayerFarming.Location != FollowerLocation.Base ||
				(uint)arg1 != MpSession.RoomEpoch ||
				(fert != InventoryItem.ITEM_TYPE.POOP_ROTSTONE && !InventoryItem.AllPoops.Contains(fert)) ||
				(brain.IsGroundFrozen ? fert != InventoryItem.ITEM_TYPE.POOP_ROTSTONE : !brain.CanFertilize()))
			{
				SendActionResult(reqId, op, false, "Plot cannot be fertilized");
				return;
			}
			if (Inventory.GetItemQuantity((int)fert) <= 0)
			{
				SendActionResult(reqId, op, false, "Not enough fertilizer");
				return;
			}
			Inventory.ChangeItemQuantity((int)fert, -1);
			brain.AddFertilizer(fert);
			brain.Data.BenefitedFromFertilizer = brain.HasFertilized();
			if ((int)fert == 143 && !brain.IsFullyGrown)
			{
				brain.ForceFullyGrown();
			}
			if (plot != null)
			{
				plot.UpdateCropImage();
			}
			InventorySync.MarkDirty();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.KitchenQueue:
		{
			InventoryItem.ITEM_TYPE meal = (InventoryItem.ITEM_TYPE)arg0;
			StructureBrain brain = StructureSync.FindBrain(structureId, structureType, pos, site: false);
			if (brain?.Data == null)
			{
				SendActionResult(reqId, op, false, "Kitchen not found");
				return;
			}
			if (!CookingData.CanMakeMeal(meal))
			{
				SendActionResult(reqId, op, false, "Not enough ingredients");
				return;
			}
			List<InventoryItem> recipe = CookingData.GetRecipe(meal)[0];
			foreach (InventoryItem ing in recipe)
			{
				Inventory.ChangeItemQuantity(ing.type, -ing.quantity);
			}
			brain.Data.QueuedMeals.Add(new Interaction_Kitchen.QueuedMeal
			{
				MealType = meal,
				CookingDuration = CookingData.GetMealCookDuration(meal),
				CookedTime = 0f,
				Ingredients = CookingData.GetRecipeSimplified(meal)
			});
			InventorySync.MarkDirty();
			StructureDataSync.ForcePush(brain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.KitchenUnqueue:
		{
			int index = arg0;
			StructureBrain brain = StructureSync.FindBrain(structureId, structureType, pos, site: false);
			if (brain?.Data?.QueuedMeals == null || index < 0 || index >= brain.Data.QueuedMeals.Count)
			{
				SendActionResult(reqId, op, false, "Meal already removed");
				return;
			}
			Interaction_Kitchen.QueuedMeal q = brain.Data.QueuedMeals[index];
			if (q.Ingredients != null)
			{
				foreach (InventoryItem ing in q.Ingredients)
				{
					Inventory.AddItem(ing.type, ing.quantity);
				}
			}
			brain.Data.QueuedMeals.RemoveAt(index);
			InventorySync.MarkDirty();
			StructureDataSync.ForcePush(brain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.KitchenCook:
		{
			// arg0 = outcome (0=normal, 1=burned/undercooked)
			Interaction_Kitchen kitchen = FindNearest<Interaction_Kitchen>(pos, 4f);
			if (kitchen?.StructureInfo == null || kitchen.StructureInfo.QueuedMeals.Count <= 0)
			{
				SendActionResult(reqId, op, false, "No queued meal");
				return;
			}
			if (arg0 != 0)
			{
				kitchen.StructureInfo.QueuedMeals[0].MealType = InventoryItem.ITEM_TYPE.MEAL_BURNED;
			}
			kitchen.MealFinishedCooking();
			StructureDataSync.ForcePush(kitchen.structure?.Brain);
			InventorySync.MarkDirty();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.RefineryQueue:
		{
			InventoryItem.ITEM_TYPE itemType = (InventoryItem.ITEM_TYPE)arg0;
			int variant = arg1;
			StructureBrain brain = StructureSync.FindBrain(structureId, structureType, pos, site: false);
			if (brain?.Data == null)
			{
				SendActionResult(reqId, op, false, "Refinery not found");
				return;
			}
			List<StructuresData.ItemCost> costs = Structures_Refinery.GetCost(itemType, variant);
			foreach (StructuresData.ItemCost cost in costs)
			{
				if (Inventory.GetItemQuantity((int)cost.CostItem) < cost.CostValue)
				{
					SendActionResult(reqId, op, false, "Not enough materials");
					return;
				}
			}
			foreach (StructuresData.ItemCost cost in costs)
			{
				Inventory.ChangeItemQuantity((int)cost.CostItem, -cost.CostValue);
			}
			brain.Data.QueuedResources.Add(itemType);
			brain.Data.QueuedRefineryVariants.Add(variant);
			if (itemType == InventoryItem.ITEM_TYPE.YEW_HOLY)
			{
				ObjectiveManager.CompleteCustomObjective(Objectives.CustomQuestTypes.RefineChargedRostone);
			}
			FindNearest<Interaction_Refinery>(pos, 4f)?.CheckPhase();
			InventorySync.MarkDirty();
			StructureDataSync.ForcePush(brain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.RefineryUnqueue:
		{
			int index = arg0;
			StructureBrain brain = StructureSync.FindBrain(structureId, structureType, pos, site: false);
			if (brain?.Data?.QueuedResources == null || index < 0 || index >= brain.Data.QueuedResources.Count)
			{
				SendActionResult(reqId, op, false, "Item already refined");
				return;
			}
			InventoryItem.ITEM_TYPE itemType = brain.Data.QueuedResources[index];
			int variant = (index < brain.Data.QueuedRefineryVariants.Count) ? brain.Data.QueuedRefineryVariants[index] : 0;
			brain.Data.QueuedResources.RemoveAt(index);
			if (index < brain.Data.QueuedRefineryVariants.Count)
			{
				brain.Data.QueuedRefineryVariants.RemoveAt(index);
			}
			foreach (StructuresData.ItemCost cost in Structures_Refinery.GetCost(itemType, variant))
			{
				Inventory.AddItem((int)cost.CostItem, cost.CostValue);
			}
			if (index == 0)
			{
				brain.Data.Progress = 0f;
			}
			FindNearest<Interaction_Refinery>(pos, 4f)?.CheckPhase();
			InventorySync.MarkDirty();
			StructureDataSync.ForcePush(brain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.PrisonImprison:
		{
			Interaction_Prison prison = FindNearest<Interaction_Prison>(pos, 4f);
			FollowerInfo info = FollowerInfo.GetInfoByID(arg0);
			if (prison == null || info == null || (prison.StructureInfo != null && prison.StructureInfo.FollowerID != -1))
			{
				SendActionResult(reqId, op, false, "Prison unavailable");
				return;
			}
			prison.playerFarming = Slots.Remote ?? Slots.Local;
			prison.state = prison.playerFarming?.state;
			MethodInfo m = AccessTools.Method(typeof(Interaction_Prison), "ImprisonFollower");
			m?.Invoke(prison, new object[] { FollowerBrain.GetOrCreateBrain(info) });
			StructureDataSync.ForcePush(prison.Structure?.Brain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.PrisonRelease:
		{
			Interaction_Prison prison = FindNearest<Interaction_Prison>(pos, 4f);
			if (prison == null || prison.StructureInfo == null || prison.StructureInfo.FollowerID == -1)
			{
				SendActionResult(reqId, op, false, "Prison is empty");
				return;
			}
			prison.playerFarming = Slots.Remote ?? Slots.Local;
			prison.state = prison.playerFarming?.state;
			prison.ReleaseFollower();
			StructureDataSync.ForcePush(prison.Structure?.Brain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.PrisonReeducate:
		{
			Interaction_Prison prison = FindNearest<Interaction_Prison>(pos, 4f);
			if (prison == null || prison.StructureInfo == null || prison.StructureInfo.FollowerID == -1)
			{
				SendActionResult(reqId, op, false, "Prison is empty");
				return;
			}
			Follower prisoner = FollowerManager.FindFollowerByID(prison.StructureInfo.FollowerID);
			if (prisoner?.Brain?.Stats == null || prisoner.Brain.Stats.ReeducatedAction)
			{
				SendActionResult(reqId, op, false, "Already re-educated today");
				return;
			}
			prison.playerFarming = Slots.Remote ?? Slots.Local;
			prison.state = prison.playerFarming?.state;
			MethodInfo m = AccessTools.Method(typeof(Interaction_Prison), "ReEducate");
			if (m != null && m.Invoke(prison, null) is IEnumerator routine)
			{
				prison.StartCoroutine(routine);
			}
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.CryptWithdraw:
		{
			Interaction_Crypt crypt = FindNearest<Interaction_Crypt>(pos, 4f);
			FollowerInfo body = FollowerInfo.GetInfoByID(arg0, includeDead: true);
			if (crypt == null || body == null)
			{
				SendActionResult(reqId, op, false, "Body not found in crypt");
				return;
			}
			crypt.playerFarming = Slots.Remote ?? Slots.Local;
			crypt.state = crypt.playerFarming?.state;
			MethodInfo m = AccessTools.Method(typeof(Interaction_Crypt), "SpawnBody");
			m?.Invoke(crypt, new object[] { body });
			StructureDataSync.ForcePush(crypt.structureBrain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.DemonSummon:
		{
			Interaction_DemonSummoner summoner = FindNearest<Interaction_DemonSummoner>(pos, 4f);
			FollowerInfo info = FollowerInfo.GetInfoByID(arg0);
			if (summoner == null || info == null)
			{
				SendActionResult(reqId, op, false, "Follower unavailable for demon summon");
				return;
			}
			summoner.playerFarming = Slots.Remote ?? Slots.Local;
			summoner.state = summoner.playerFarming?.state;
			MethodInfo m = AccessTools.Method(typeof(Interaction_DemonSummoner), "OnFollowerChosenForConversion");
			m?.Invoke(summoner, new object[] { info });
			StructureDataSync.ForcePush(summoner.Structure?.Brain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.MissionarySend:
		{
			Interaction_Missionaries missionary = FindNearest<Interaction_Missionaries>(pos, 4f);
			FollowerInfo info = FollowerInfo.GetInfoByID(arg0);
			InventoryItem.ITEM_TYPE targetItem = (InventoryItem.ITEM_TYPE)arg1;
			if (missionary == null || info == null)
			{
				SendActionResult(reqId, op, false, "Missionary unavailable");
				return;
			}
			missionary.playerFarming = Slots.Remote ?? Slots.Local;
			missionary.state = missionary.playerFarming?.state;
			MethodInfo m = AccessTools.Method(typeof(Interaction_Missionaries), "OnSentFollowerOnMissionary");
			m?.Invoke(missionary, new object[] { info, targetItem });
			StructureDataSync.ForcePush(missionary.Structure?.Brain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.LogisticsCommit:
		{
			// arg0 = slotIndex (-1 = remove matching root/target), arg1 = rootType, arg2 = targetType
			StructureBrain brain = StructureSync.FindBrain(structureId, structureType, pos, site: false);
			if (brain?.Data == null)
			{
				SendActionResult(reqId, op, false, "Logistics station not found");
				return;
			}
			StructureBrain.TYPES root = (StructureBrain.TYPES)ApiParity.FromWire(typeof(StructureBrain.TYPES).Name, arg1);
			StructureBrain.TYPES target = (StructureBrain.TYPES)ApiParity.FromWire(typeof(StructureBrain.TYPES).Name, arg2);
			if (arg0 < 0)
			{
				for (int i = brain.Data.LogisticSlots.Count - 1; i >= 0; i--)
				{
					if (brain.Data.LogisticSlots[i].RootStructureType == root && brain.Data.LogisticSlots[i].TargetStructureType == target)
					{
						brain.Data.LogisticSlots.RemoveAt(i);
						break;
					}
				}
			}
			else
			{
				while (brain.Data.LogisticSlots.Count <= arg0)
				{
					brain.Data.LogisticSlots.Add(new StructuresData.LogisticsSlot());
				}
				brain.Data.LogisticSlots[arg0].RootStructureType = root;
				brain.Data.LogisticSlots[arg0].TargetStructureType = target;
			}
			StructureDataSync.ForcePush(brain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.TailorQueue:
		{
			FollowerClothingType clothingType = (FollowerClothingType)arg0;
			string variant = strArg ?? "";
			StructureBrain brain = StructureSync.FindBrain(structureId, structureType, pos, site: false);
			ClothingData data = TailorManager.GetClothingData(clothingType);
			if (brain?.Data == null || data == null || !data.CanBeCrafted)
			{
				SendActionResult(reqId, op, false, "Cannot craft outfit");
				return;
			}
			foreach (ClothingData.CostItem item in new List<ClothingData.CostItem>(data.Cost))
			{
				Inventory.ChangeItemQuantity(item.ItemType, -item.Cost);
			}
			brain.Data.QueuedClothings.Add(new StructuresData.ClothingStruct
			{
				ClothingType = clothingType,
				Variant = variant
			});
			InventorySync.MarkDirty();
			StructureDataSync.ForcePush(brain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.TailorUnqueue:
		{
			int index = arg0;
			StructureBrain brain = StructureSync.FindBrain(structureId, structureType, pos, site: false);
			if (brain?.Data?.QueuedClothings == null || index < 0 || index >= brain.Data.QueuedClothings.Count)
			{
				SendActionResult(reqId, op, false, "Outfit already removed");
				return;
			}
			StructuresData.ClothingStruct c = brain.Data.QueuedClothings[index];
			ClothingData data = TailorManager.GetClothingData(c.ClothingType);
			if (data != null)
			{
				foreach (ClothingData.CostItem item in new List<ClothingData.CostItem>(data.Cost))
				{
					Inventory.AddItem(item.ItemType, item.Cost);
				}
			}
			brain.Data.QueuedClothings.RemoveAt(index);
			InventorySync.MarkDirty();
			StructureDataSync.ForcePush(brain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.TailorCook:
		{
			Interaction_Tailor tailor = FindNearest<Interaction_Tailor>(pos, 4f);
			if (tailor == null || tailor.Brain?.Data?.QueuedClothings == null || tailor.Brain.Data.QueuedClothings.Count <= 0)
			{
				SendActionResult(reqId, op, false, "No outfit queued");
				return;
			}
			tailor.MealFinishedCooking(arg0 != 0);
			StructureDataSync.ForcePush(tailor.Brain);
			InventorySync.MarkDirty();
			ProgressSync.PushSoon();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.TailorAssign:
		{
			Follower follower = FollowerManager.FindFollowerByID(arg0);
			FollowerClothingType clothingType = (FollowerClothingType)arg1;
			string variant = strArg ?? "";
			if (follower?.Brain == null)
			{
				SendActionResult(reqId, op, false, "Follower not found");
				return;
			}
			follower.Brain.AssignClothing(clothingType, variant);
			if (!DataManager.Instance.ClothingAssigned.Contains(clothingType) && clothingType != FollowerClothingType.None)
			{
				DataManager.Instance.ClothingAssigned.Add(clothingType);
			}
			DataManager.Instance.AssignedFollowersOutfits = true;
			FollowerBrain.SetFollowerCostume(follower.Spine.Skeleton, follower.Brain._directInfoAccess, hooded: false, forceUpdate: true);
			ObjectiveManager.CompleteAssignClothingObjective(clothingType, follower.Brain.Info.ID);
			ProgressSync.PushSoon();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.TraitManipulate:
		{
			Interaction_TraitManipulator manip = FindNearest<Interaction_TraitManipulator>(pos, 4f);
			FollowerInfo info = FollowerInfo.GetInfoByID(arg0);
			if (manip == null || info == null)
			{
				SendActionResult(reqId, op, false, "Trait manipulator unavailable");
				return;
			}
			manip.playerFarming = Slots.Remote ?? Slots.Local;
			manip.state = manip.playerFarming?.state;
			MethodInfo m = AccessTools.Method(typeof(Interaction_TraitManipulator), "ManipulateFollower");
			m?.Invoke(manip, new object[]
			{
				FollowerBrain.GetOrCreateBrain(info),
				(UITraitManipulatorMenuController.Type)arg1,
				(FollowerTrait.TraitType)arg2
			});
			InventorySync.MarkDirty();
			StructureDataSync.ForcePush(manip.Structure?.Brain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.MatingStart:
		{
			Interaction_MatingTent tent = FindNearest<Interaction_MatingTent>(pos, 4f);
			Follower f1 = FollowerManager.FindFollowerByID(arg0);
			Follower f2 = FollowerManager.FindFollowerByID(arg1);
			if (tent == null || f1 == null || f2 == null || Inventory.GetItemQuantity(InventoryItem.ITEM_TYPE.PLEASURE_POINT) <= 0)
			{
				SendActionResult(reqId, op, false, "Cannot start mating");
				return;
			}
			tent.playerFarming = Slots.Remote ?? Slots.Local;
			tent.state = tent.playerFarming?.state;
			tent.follower1 = f1;
			tent.follower2 = f2;
			MethodInfo m = AccessTools.Method(typeof(Interaction_MatingTent), "SexyTimeIE");
			if (m != null && m.Invoke(tent, null) is IEnumerator routine)
			{
				tent.StartCoroutine(routine);
			}
			InventorySync.MarkDirty();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.RanchDeposit:
		{
			Interaction_Ranch ranch = FindNearest<Interaction_Ranch>(pos, 4f);
			InventoryItem.ITEM_TYPE animalType = (InventoryItem.ITEM_TYPE)arg0;
			if (ranch == null || ranch.IsFull || Inventory.GetItemQuantity((int)animalType) <= 0)
			{
				SendActionResult(reqId, op, false, "Ranch unavailable or no animal");
				return;
			}
			Inventory.ChangeItemQuantity((int)animalType, -1);
			DataManager.Instance.RanchingAnimalsAdded++;
			StructuresData.Ranchable_Animal animal = new StructuresData.Ranchable_Animal
			{
				Type = animalType,
				Ears = arg1,
				Head = arg2
			};
			ranch.AddAnimal(animal, null);
			InventorySync.MarkDirty();
			StructureDataSync.ForcePush(ranch.Brain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.RanchMate:
		{
			Interaction_RanchHutch hutch = FindNearest<Interaction_RanchHutch>(pos, 4f);
			if (hutch == null || Inventory.GetItemQuantity(InventoryItem.ITEM_TYPE.PLEASURE_POINT) <= 0)
			{
				SendActionResult(reqId, op, false, "Not enough Sin or hutch busy");
				return;
			}
			Interaction_Ranchable a1 = Interaction_Ranchable.Ranchables.Find((Interaction_Ranchable x) => x?.Animal != null && x.Animal.ID == arg0);
			Interaction_Ranchable a2 = Interaction_Ranchable.Ranchables.Find((Interaction_Ranchable x) => x?.Animal != null && x.Animal.ID == arg1);
			if (a1 == null || a2 == null)
			{
				SendActionResult(reqId, op, false, "Animals not found");
				return;
			}
			hutch.playerFarming = Slots.Remote ?? Slots.Local;
			hutch.state = hutch.playerFarming?.state;
			MethodInfo m = AccessTools.Method(typeof(Interaction_RanchHutch), "StartMating");
			if (m != null && m.Invoke(hutch, new object[] { a1.Animal, a2.Animal }) is IEnumerator routine)
			{
				hutch.StartCoroutine(routine);
			}
			InventorySync.MarkDirty();
			StructureDataSync.ForcePush(hutch.Brain);
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.RanchSacrifice:
		{
			Interaction_RanchChoppingBlock block = FindNearest<Interaction_RanchChoppingBlock>(pos, 4f);
			Interaction_Ranchable target = Interaction_Ranchable.Ranchables.Find((Interaction_Ranchable x) => x?.Animal != null && x.Animal.ID == arg0);
			if (block == null || target == null)
			{
				SendActionResult(reqId, op, false, "Animal not found");
				return;
			}
			foreach (Structures_Ranch r in StructureManager.GetAllStructuresOfType<Structures_Ranch>())
			{
				r.RemoveAnimal(target.Animal);
				StructureDataSync.ForcePush(r);
			}
			block.playerFarming = Slots.Remote ?? Slots.Local;
			block.state = block.playerFarming?.state;
			MethodInfo m = AccessTools.Method(typeof(Interaction_RanchChoppingBlock), "SacrificeRanchableRoutine");
			if (m != null && m.Invoke(block, new object[] { target }) is IEnumerator routine)
			{
				block.StartCoroutine(routine);
			}
			InventorySync.MarkDirty();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.ReapSouls:
		{
			Interaction_ReapSouls reap = FindNearest<Interaction_ReapSouls>(pos, 4f);
			FollowerInfo f0 = FollowerInfo.GetInfoByID(arg0, includeDead: true);
			FollowerInfo f1 = FollowerInfo.GetInfoByID(arg1, includeDead: true);
			FollowerInfo f2 = FollowerInfo.GetInfoByID(arg2, includeDead: true);
			if (reap == null || f0 == null || f1 == null || f2 == null)
			{
				SendActionResult(reqId, op, false, "Selected dead followers unavailable");
				return;
			}
			reap.playerFarming = Slots.Remote ?? Slots.Local;
			reap.state = reap.playerFarming?.state;
			MethodInfo m = AccessTools.Method(typeof(Interaction_ReapSouls), "ReapSoul");
			if (m != null && m.Invoke(reap, new object[] { new List<FollowerInfo> { f0, f1, f2 } }) is IEnumerator routine)
			{
				reap.StartCoroutine(routine);
			}
			InventorySync.MarkDirty();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.BuyShopItem:
		{
			Interaction_BuyItem buyItem = FindNearest<Interaction_BuyItem>(pos, 4f);
			if (buyItem?.itemForSale == null || buyItem.Activated)
			{
				SendActionResult(reqId, op, false, "Item already bought");
				return;
			}
			int cost = buyItem.GetCost();
			int costType = (int)buyItem.itemForSale.costType;
			if (Inventory.GetItemQuantity(costType) < cost)
			{
				SendActionResult(reqId, op, false, "Not enough resources");
				return;
			}
			Inventory.ChangeItemQuantity(costType, -cost);
			buyItem.Activated = true;
			buyItem.itemForSale.Bought = true;
			int kind = buyItem.itemForSale.Decoration ? 1 : (buyItem.itemForSale.TarotCard ? 2 : 0);
			int rewardId = 0;
			if (buyItem.itemForSale.Decoration)
			{
				StructureBrain.TYPES deco = buyItem.itemForSale.decorationToBuy;
				rewardId = (int)deco;
				StructuresData.CompleteResearch(deco);
				StructuresData.SetRevealed(deco);
				if (buyItem.shopKeeperManager != null)
				{
					DataManager.Instance.UpdateShop(buyItem.shopKeeperManager.shop);
				}
				buyItem.gameObject.SetActive(false);
				ProgressSync.PushSoon();
			}
			else if (buyItem.itemForSale.TarotCard)
			{
				rewardId = (int)buyItem.itemForSale.Card;
				if (buyItem.shopKeeperManager != null)
				{
					DataManager.Instance.UpdateShop(buyItem.shopKeeperManager.shop);
				}
				UnityEngine.Object.Destroy(buyItem.gameObject);
			}
			InventorySync.MarkDirty();
			SendActionResult(reqId, op, true, "", kind, rewardId, buyItem.transform.position);
			return;
		}
		case GuestActionOp.TraderBuy:
		{
			Interaction_Trader trader = FindNearest<Interaction_Trader>(pos, 4f);
			InventoryItem.ITEM_TYPE item = (InventoryItem.ITEM_TYPE)arg0;
			if (trader?.TraderInfo == null)
			{
				SendActionResult(reqId, op, false, "Trader not found");
				return;
			}
			TraderTrackerItems ti = trader.TraderInfo.itemsToTrade.Find((TraderTrackerItems x) => x.itemForTrade == item);
			int cost = ti != null ? ti.SellPriceActual : 0;
			if (ti == null || Inventory.GetItemQuantity(20) < cost)
			{
				SendActionResult(reqId, op, false, "Not enough coins");
				return;
			}
			Inventory.ChangeItemQuantity(20, -cost);
			ti.BuyOffset = Mathf.Min(ti.BuyOffset + 2, 100);
			InventoryItem.Spawn(item, 1, trader.transform.position);
			InventorySync.MarkDirty();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.TraderSell:
		{
			Interaction_Trader trader = FindNearest<Interaction_Trader>(pos, 4f);
			InventoryItem.ITEM_TYPE item = (InventoryItem.ITEM_TYPE)arg0;
			if (trader?.TraderInfo == null || Inventory.GetItemQuantity((int)item) <= 0)
			{
				SendActionResult(reqId, op, false, "No item to sell");
				return;
			}
			TraderTrackerItems ti = trader.TraderInfo.itemsToTrade.Find((TraderTrackerItems x) => x.itemForTrade == item);
			int gain = ti != null ? ti.BuyPriceActual : 1;
			Inventory.ChangeItemQuantity((int)item, -1);
			if (ti != null)
			{
				ti.BuyOffset = Mathf.Min(ti.BuyOffset + 2, 100);
			}
			InventoryItem.Spawn(InventoryItem.ITEM_TYPE.BLACK_GOLD, gain, trader.transform.position);
			InventorySync.MarkDirty();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.SeedShopBuy:
		{
			Interaction_SeedShop shop = FindNearest<Interaction_SeedShop>(pos, 4f);
			InventoryItem.ITEM_TYPE item = (InventoryItem.ITEM_TYPE)arg0;
			if (shop?.TraderInfo == null)
			{
				SendActionResult(reqId, op, false, "Seed shop not found");
				return;
			}
			TraderTrackerItems ti = shop.TraderInfo.itemsToTrade.Find((TraderTrackerItems x) => x.itemForTrade == item);
			int cost = ti != null ? ti.SellPriceActual : 0;
			if (ti == null || Inventory.GetItemQuantity(20) < cost)
			{
				SendActionResult(reqId, op, false, "Not enough coins");
				return;
			}
			Inventory.ChangeItemQuantity(20, -cost);
			InventoryItem.Spawn(item, 1, shop.transform.position);
			InventorySync.MarkDirty();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.GofernonBuy:
		{
			Interaction_GofernonRotburn shop = FindNearest<Interaction_GofernonRotburn>(pos, 4f);
			InventoryItem.ITEM_TYPE item = (InventoryItem.ITEM_TYPE)arg0;
			int price = Mathf.Max(0, arg1);
			if (shop == null || Inventory.GetItemQuantity(20) < price)
			{
				SendActionResult(reqId, op, false, "Not enough coins");
				return;
			}
			Inventory.ChangeItemQuantity(20, -price);
			InventoryItem.Spawn(item, 1, shop.transform.position + new Vector3(0f, -0.3f));
			InventorySync.MarkDirty();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.WoolShrineDeposit:
		{
			if (Inventory.GetItemQuantity(InventoryItem.ITEM_TYPE.WOOL) <= 0)
			{
				SendActionResult(reqId, op, false, "Not enough wool");
				return;
			}
			Inventory.ChangeItemQuantity(InventoryItem.ITEM_TYPE.WOOL, -1);
			ObjectiveManager.GiveItem(InventoryItem.ITEM_TYPE.WOOL);
			DataManager.Instance.LandResourcesGiven++;
			int level = DataManager.Instance.LambTownLevel;
			if (DataManager.Instance.LandResourcesGiven >= Mathf.Clamp((level + 1) * 10, 10, 100) && level + 1 < 20)
			{
				DataManager.Instance.LandResourcesGiven = 0;
				DataManager.Instance.LambTownLevel++;
			}
			InventorySync.MarkDirty();
			ProgressSync.PushSoon();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.FlowerPotDeposit:
		{
			InventoryItem.ITEM_TYPE flower = (InventoryItem.ITEM_TYPE)arg0;
			if (Inventory.GetItemQuantity((int)flower) <= 0)
			{
				SendActionResult(reqId, op, false, "Not enough flowers");
				return;
			}
			Inventory.ChangeItemQuantity((int)flower, -1);
			Interaction_FlowerPotWoolhaven pot = FindNearest<Interaction_FlowerPotWoolhaven>(pos, 4f);
			if (pot != null)
			{
				DataManager.IncrementFlowerPotProgress(pot.ID);
			}
			InventorySync.MarkDirty();
			ProgressSync.PushSoon();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.FishermanGive:
		{
			Interaction_FishermanRatoo ratoo = FindNearest<Interaction_FishermanRatoo>(pos, 4f);
			InventoryItem.ITEM_TYPE fish = (InventoryItem.ITEM_TYPE)arg0;
			if (ratoo == null || Inventory.GetItemQuantity((int)fish) <= 0)
			{
				SendActionResult(reqId, op, false, "No matching fish");
				return;
			}
			ratoo.playerFarming = Slots.Remote ?? Slots.Local;
			ratoo.state = ratoo.playerFarming?.state;
			MethodInfo m = AccessTools.Method(typeof(Interaction_FishermanRatoo), "GiveItem");
			if (m != null && m.Invoke(ratoo, new object[] { fish }) is IEnumerator routine)
			{
				ratoo.StartCoroutine(routine);
			}
			InventorySync.MarkDirty();
			ProgressSync.PushSoon();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.DirectHostAction:
		{
			Interaction ix = Find(strArg, pos, 4f);
			PlayerFarming actor = Slots.Local;
			if (ix == null || actor == null || actor.state == null)
			{
				SendActionResult(reqId, op, false, "Interaction unavailable");
				return;
			}
			Refresh(ix);
			ix.OnInteract(actor.state);
			InventorySync.ResendSoon(2f);
			ProgressSync.PushSoon();
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.PickupLoot:
		{
			InventorySync.HostApplyGuestPickup((uint)structureId, pos, (InventoryItem.ITEM_TYPE)arg0, arg1, (FollowerLocation)arg2);
			return;
		}
		case GuestActionOp.RepairStructure:
		{
			StructureBrain brain = StructureSync.FindBrain(structureId, structureType, pos, site: false, 1.5f);
			if (brain == null && arg2 == 1)
			{
				brain = StructureSync.FindBrain(structureId, StructureBrain.TYPES.BED, pos, site: false, 1.5f)
					?? StructureSync.FindBrain(structureId, StructureBrain.TYPES.BED_2, pos, site: false, 1.5f)
					?? StructureSync.FindBrain(structureId, StructureBrain.TYPES.BED_3, pos, site: false, 1.5f)
					?? StructureSync.FindBrain(structureId, StructureBrain.TYPES.SHARED_HOUSE, pos, site: false, 1.5f);
			}
			if (brain?.Data == null)
			{
				SendActionResult(reqId, op, false, "Structure not found");
				return;
			}
			bool isDefrost = arg2 == 2;
			bool needsRepair = isDefrost ? brain.Data.IsSnowedUnder : (brain.Data.IsCollapsed || brain.Data.IsSnowedUnder);
			if (!needsRepair)
			{
				SendActionResult(reqId, op, true);
				return;
			}
			if (arg1 > 0 && Inventory.GetItemQuantity(arg0) < arg1)
			{
				InventorySync.MarkDirty();
				SendActionResult(reqId, op, false, "Not enough resources to repair");
				return;
			}
			if (arg1 > 0)
			{
				Inventory.ChangeItemQuantity(arg0, -arg1);
			}
			if (isDefrost)
			{
				brain.Defrost();
			}
			else if (brain is Structures_Bed bed)
			{
				bed.Rebuild();
			}
			else
			{
				brain.Repaired();
			}
			InventorySync.MarkDirty();
			StructureStateSync.ForcePushNow();
			MpLog.Info($"{MpSession.PeerName} repaired {brain.Data.Type} (id {brain.Data.ID})");
			SendActionResult(reqId, op, true);
			return;
		}
		case GuestActionOp.ExtinguishStructure:
		{
			StructureBrain brain = StructureSync.FindBrain(structureId, structureType, pos, site: false, 1.5f);
			if (brain?.Data != null && brain.Data.IsAflame)
			{
				brain.SetExtinguished();
				StructureStateSync.ForcePushNow();
				MpLog.Info($"{MpSession.PeerName} extinguished {brain.Data.Type} (id {brain.Data.ID})");
			}
			SendActionResult(reqId, op, true);
			return;
		}
		}
	}
}
