using System;
using System.Collections;
using System.Collections.Generic;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.UI;
using Lamb.UI;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

// The host owns all cult progression counters (Divine Inspiration, Commandment Stones,
// Doctrines, Crown Abilities, Fleeces). A guest requests atomic commits and applies
// the host's authoritative result — never duping stones or silently wasting unlocks.
internal static class CultSync
{
	internal enum Op : byte
	{
		Upgrade = 0,
		Shrine = 1,
		Stone = 2,
		Doctrine = 3,
		GodTear = 4,
		DevotionXp = 5,
		CrownAbility = 6,
		Fleece = 7,
		PlayerTreeUpgrade = 8
	}

	private static uint _sent, _received, _pending;
	private static float _expires, _balanceDue;
	private static UIUpgradeTreeMenuController _menu;
	private static UpgradeTreeNode _node;
	private static (int level, int xp, int points, int total, int pieces, int stones) _previous;
	private static readonly HashSet<int> Collected = new HashSet<int>();
	private static uint _stoneEpoch;

	// Pending guest Doctrine RPC wait state
	private static uint _pendingDoctrineReq;
	private static bool _doctrineDone;
	private static bool _doctrineAccepted;
	private static DoctrineUpgradeSystem.DoctrineType _doctrineResultType;
	private static SermonCategory _doctrineResultCategory;
	private static int _doctrineResultLevel;
	private static int _doctrineResultStones;

	internal static bool PlayingUnlock { get; private set; }
	internal static bool ApplyingUpgrade { get; private set; }
	internal static bool ApplyingDoctrine { get; private set; }
	internal static bool ApplyingXp { get; private set; }
	internal static bool SkipNextStoneDecrement { get; set; }
	internal static bool InTreeReveal { get; set; }

	internal static void Register()
	{
		MpSession.Register(MsgId.CultBalance, ReadBalance);
		MpSession.Register(MsgId.CultRequest, Receive);
		MpSession.Register(MsgId.CultResult, Result);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			EndPurchase(false, UpgradeSystem.Type.Count, -1, -1, -1);
			_sent = _received = _stoneEpoch = 0;
			_pendingDoctrineReq = 0;
			_doctrineDone = true;
			_doctrineAccepted = false;
			SkipNextStoneDecrement = false;
			ApplyingUpgrade = false;
			ApplyingDoctrine = false;
			ApplyingXp = false;
			InTreeReveal = false;
			_balanceDue = 0;
			Collected.Clear();
		};
	}

	/// <summary>
	/// Ensures PlayerDoctrineStone is never null on Goat (players[1]) by sharing Lamb's component.
	/// Prevents NRE in Interaction_DoctrineStone.Collect, HUDDoctrineStoneCount.Fly, and DoctrineController.
	/// </summary>
	internal static void EnsureDoctrineStone(PlayerFarming player)
	{
		if (player == null || player.PlayerDoctrineStone != null)
		{
			return;
		}
		if (PlayerFarming.players != null && PlayerFarming.players.Count > 0 && PlayerFarming.players[0] != null && PlayerFarming.players[0].PlayerDoctrineStone != null)
		{
			player.PlayerDoctrineStone = PlayerFarming.players[0].PlayerDoctrineStone;
		}
	}

	private static void Tick()
	{
		if (!MpSession.Connected) return;
		if (_stoneEpoch != MpSession.RoomEpoch)
		{
			Collected.Clear();
			_stoneEpoch = MpSession.RoomEpoch;
		}
		if (MpSession.IsHost) Publish(false);
		else if (_pending != 0 && Time.unscaledTime > _expires)
		{
			EndPurchase(false, UpgradeSystem.Type.Count, -1, -1, -1);
			MpSession.Say("Нет ответа хоста. Проверьте улучшение в дереве.");
		}
	}

	internal static void Publish(bool force)
	{
		var data = DataManager.Instance;
		if (data == null || !MpSession.IsHost || !MpSession.Connected) return;
		var balance = (data.Level, data.XP, data.AbilityPoints, data.DoctrineStoneTotalCount,
			data.DoctrineCurrentCount, data.CompletedDoctrineStones);
		if (!force && _previous == balance && Time.unscaledTime < _balanceDue) return;
		_previous = balance;
		_balanceDue = Time.unscaledTime + 2f;
		MpSession.Send(MsgId.CultBalance, w =>
		{
			w.WriteInt(balance.Level);
			w.WriteInt(balance.XP);
			w.WriteInt(balance.AbilityPoints);
			w.WriteInt(balance.DoctrineStoneTotalCount);
			w.WriteInt(balance.DoctrineCurrentCount);
			w.WriteInt(balance.CompletedDoctrineStones);
		}, reliable: true);
	}

	private static void ReadBalance(NetReader reader)
	{
		if (!MpSession.IsClient || !MpSession.Connected || DataManager.Instance == null) return;
		var data = DataManager.Instance;
		int level = reader.ReadInt(), xp = reader.ReadInt(), points = reader.ReadInt();
		int total = reader.ReadInt(), pieces = reader.ReadInt(), stones = reader.ReadInt();
		int prevPoints = data.AbilityPoints;
		int prevStones = data.CompletedDoctrineStones;
		bool refreshXp = level != data.Level || xp != data.XP || points != prevPoints;
		bool stonesChanged = stones != prevStones;
		data.Level = level;
		data.XP = xp;
		data.AbilityPoints = points;
		data.DoctrineStoneTotalCount = total;
		data.DoctrineCurrentCount = pieces;
		data.CompletedDoctrineStones = stones;
		if (points != prevPoints)
		{
			try { UpgradeSystem.OnAbilityPointDelta?.Invoke(); } catch { }
		}
		if (stonesChanged)
		{
			try
			{
				if (stones > prevStones) PlayerDoctrineStone.OnIncreaseCount?.Invoke();
				else PlayerDoctrineStone.OnDecreaseCount?.Invoke();
				if (HUDDoctrineStoneCount.Instance != null) HUDDoctrineStoneCount.Instance.UpdateCount();
			}
			catch { }
		}
		if (refreshXp && Slots.Local != null)
		{
			try { PlayerFarming.OnGetXP?.Invoke(); } catch { }
		}
	}

	private static uint Request(Op op, int value, Vector3 point, int arg1 = 0, int arg2 = 0)
	{
		uint id = ++_sent;
		MpSession.Send(MsgId.CultRequest, w =>
		{
			w.WriteUInt(MpSession.RoomEpoch);
			w.WriteUInt(id);
			w.WriteByte((byte)op);
			w.WriteInt(value);
			w.WriteVector3(point);
			w.WriteInt(arg1);
			w.WriteInt(arg2);
		}, reliable: true);
		return id;
	}

	internal static void Buy(UIUpgradeTreeMenuController menu, UpgradeTreeNode node)
	{
		if (_pending != 0 || node == null) return;
		_menu = menu;
		_node = node;
		_expires = Time.unscaledTime + 6f;
		_pending = Request(Op.Upgrade, ApiParity.ToWire(nameof(UpgradeSystem.Type), (int)node.Upgrade), Vector3.zero);
	}

	internal static void ProbeDuplicateUpgrade(UpgradeSystem.Type type)
	{
		if (!MpSession.IsLocalLoopback || !MpSession.IsClient || !Patches.DevSandboxPatches.HasIsolatedStorage) return;
		for (int i = 0; i < 2; i++)
			Request(Op.Upgrade, ApiParity.ToWire(nameof(UpgradeSystem.Type), (int)type), Vector3.zero);
	}

	private static void EndPurchase(bool accepted, UpgradeSystem.Type unlockedType, int newPoints, int newBaseTier, int newDlcTier)
	{
		var menu = _menu;
		var node = _node;
		_menu = null;
		_node = null;
		_pending = 0;

		if (accepted && DataManager.Instance != null)
		{
			UpgradeSystem.Type type = (unlockedType != UpgradeSystem.Type.Count)
				? unlockedType
				: (node != null ? node.Upgrade : UpgradeSystem.Type.Count);
			if (type != UpgradeSystem.Type.Count)
			{
				ApplyingUpgrade = true;
				try
				{
					if (!DataManager.Instance.UnlockedUpgrades.Contains(type))
					{
						DataManager.Instance.UnlockedUpgrades.Add(type);
					}
					DataManager.Instance.MostRecentTreeUpgrade = type;
					if (newPoints >= 0) DataManager.Instance.AbilityPoints = newPoints;
					if (newBaseTier >= 0) DataManager.Instance.CurrentUpgradeTreeTier = (UpgradeTreeNode.TreeTier)newBaseTier;
					if (newDlcTier >= 0) DataManager.Instance.DLCCurrentUpgradeTreeTier = (UpgradeTreeNode.TreeTier)newDlcTier;
					UpgradeSystem.UnlocksToReveal.Remove(type);
					try { UpgradeSystem.OnAbilityPointDelta?.Invoke(); } catch { }
					try { UpgradeSystem.OnAbilityUnlocked?.Invoke(type); } catch { }
					try { UpgradeSystem.OnBuildingUnlocked?.Invoke(); } catch { }
				}
				finally
				{
					ApplyingUpgrade = false;
				}
			}
		}

		if (menu == null || !menu.isActiveAndEnabled) return;
		if (!accepted || node == null)
		{
			if (menu._cursor != null) menu._cursor.LockPosition = false;
			menu.SetActiveStateForMenu(true);
			menu.UpdatePointsText();
			return;
		}
		PlayingUnlock = true;
		try { menu.PerformUnlock(node); }
		finally { PlayingUnlock = false; }
	}

	internal static bool CanBuy(UpgradeSystem.Type type)
	{
		var game = GameManager.GetInstance();
		var data = DataManager.Instance;
		if (game == null || data == null || data.AbilityPoints <= 0 || UpgradeSystem.GetUnlocked(type)) return false;
		if (!UpgradeSystem.PlayerHasRequiredBuildings(type)) return false;
		bool dlc = GameManager.IsDLCUnlock(type);
		if (dlc && (!data.MAJOR_DLC || !UpgradeSystem.GetUnlocked(UpgradeSystem.Type.WinterSystem))) return false;
		var config = dlc ? game.DLCUpgradeTreeConfiguration : game.UpgradeTreeConfiguration;
		if (config == null || !config.AllUpgrades.Contains(type)) return false;
		foreach (var req in config.AllUpgradesRequiringUpgrade)
			if (req.Children.Contains(type) && !UpgradeSystem.GetUnlocked(req.Upgrade)) return false;
		var current = dlc ? data.DLCCurrentUpgradeTreeTier : data.CurrentUpgradeTreeTier;
		var target = config.GetTierFromUpgrade(type);
		if (dlc && (int)target - (int)UpgradeTreeNode.TreeTier.Tier1 > data.DLCUpgradeTreeSnowIncrement) return false;
		if (target <= current) return true;
		var next = config.GetConfigForTier(current + 1);
		return target == current + 1 && next != null && next.CentralNode == type &&
			config.NumUnlockedUpgrades() >= config.NumRequiredNodesForTier(target);
	}

	private static bool BuyOnHost(UpgradeSystem.Type type)
	{
		if (!CanBuy(type) || !UpgradeSystem.UnlockAbility(type)) return false;
		var data = DataManager.Instance;
		UpgradeSystem.AbilityPoints--;
		data.MostRecentTreeUpgrade = type;
		var game = GameManager.GetInstance();
		bool dlc = GameManager.IsDLCUnlock(type);
		var config = dlc ? game.DLCUpgradeTreeConfiguration : game.UpgradeTreeConfiguration;
		var tier = dlc ? data.DLCCurrentUpgradeTreeTier : data.CurrentUpgradeTreeTier;
		var next = config.GetConfigForTier(tier + 1);
		if (next != null && config.NumUnlockedUpgrades() >= config.NumRequiredNodesForTier(tier + 1)
			&& (!next.RequiresCentralTier || next.CentralNode == type))
		{
			if (dlc) data.DLCCurrentUpgradeTreeTier = tier + 1;
			else data.CurrentUpgradeTreeTier = tier + 1;
		}
		// No shrine menu was opened on the host, so its normal close callback will not run.
		UpgradeSystem.UnlocksToReveal.Remove(type);
		game.StartCoroutine(UpgradeSystem.OnUnlockAbility(type));
		Toasts.Show(Tone.Info, "i", $"{MpSession.PeerName} открыл улучшение {type}");
		MpLog.Info($"shared inspiration spent once for {type}, remaining={data.AbilityPoints}");
		return true;
	}

	/// <summary>
	/// Guest-side AskQuestionRoutine wrapper: shows the identical Doctrine choice wheel locally,
	/// commits the chosen Doctrine atomically on Host against the shared Commandment Stone pool,
	/// and applies Host's authoritative result cleanly without double-spending or silent refusal.
	/// </summary>
	internal static IEnumerator GuestAskQuestionRoutine(Interaction_TempleAltar altar, InventoryItem.ITEM_TYPE currency)
	{
		EnsureDoctrineStone(PlayerFarming.Instance);
		EnsureDoctrineStone(altar.playerFarming);
		if (altar.playerFarming != null && altar.playerFarming.isLamb)
		{
			AudioManager.Instance.PlayOneShot("event:/sermon/sermon_speech_bubble", altar.playerFarming.gameObject);
		}
		else if (altar.playerFarming != null)
		{
			AudioManager.Instance.PlayOneShot("event:/sermon/goat_sermon_speech_bubble", altar.playerFarming.gameObject);
		}
		altar.GivenAnswer = false;
		if (currency == InventoryItem.ITEM_TYPE.CRYSTAL_DOCTRINE_STONE)
		{
			altar.RewardLevel = 5;
		}
		else
		{
			altar.RewardLevel = DoctrineUpgradeSystem.GetLevelBySermon(altar.SermonCategory) + 1;
		}
		string termToSpeak = "DoctrineUpgradeSystem/" + altar.SermonCategory.ToString() + altar.RewardLevel;
		if (altar.SermonCategory == SermonCategory.Special || altar.RewardLevel >= 5)
		{
			termToSpeak = " ";
		}
		GameObject speaker = (altar.playerFarming != null && altar.playerFarming.CameraBone != null)
			? altar.playerFarming.CameraBone
			: (Slots.Local != null ? Slots.Local.CameraBone : altar.gameObject);
		List<ConversationEntry> entries = new List<ConversationEntry>
		{
			new ConversationEntry(speaker, termToSpeak)
			{
				CharacterName = "DoctrineUpgradeSystem/DoctrinalDecision"
			}
		};
		List<DoctrineResponse> responses = new List<DoctrineResponse>
		{
			new DoctrineResponse(altar.SermonCategory, altar.RewardLevel, isFirstChoice: true, () => altar.Reply(FirstChoice: true)),
			new DoctrineResponse(altar.SermonCategory, altar.RewardLevel, isFirstChoice: false, () => altar.Reply(FirstChoice: false))
		};
		if (DoctrineUpgradeSystem.GetSermonReward(altar.SermonCategory, altar.RewardLevel, FirstChoice: false) == DoctrineUpgradeSystem.DoctrineType.None)
		{
			responses.RemoveAt(1);
		}
		if (altar.SermonCategory == SermonCategory.Special)
		{
			responses = new List<DoctrineResponse>
			{
				new DoctrineResponse(altar.SermonCategory, altar.RewardLevel, isFirstChoice: true, () => altar.Reply(FirstChoice: true))
			};
		}
		MMConversation.Play(new ConversationObject(entries, null, null, responses), CallOnConversationEnd: false, SetPlayerInactiveOnStart: false, SetPlayerIdleOnComplete: false, Translate: true, ShowLetterBox: true, SnapLetterBox: false, showControlPrompt: false);
		while (!altar.GivenAnswer)
		{
			yield return null;
		}

		DoctrineUpgradeSystem.DoctrineType chosen = DoctrineUpgradeSystem.GetSermonReward(altar.SermonCategory, altar.RewardLevel, altar.firstChoice);
		Interaction_TempleAltar.DoctrineUnlockType = chosen;
		bool isCrystal = currency == InventoryItem.ITEM_TYPE.CRYSTAL_DOCTRINE_STONE;

		_doctrineDone = false;
		_doctrineAccepted = false;
		_pendingDoctrineReq = Request(Op.Doctrine, (int)chosen, Vector3.zero, (int)altar.SermonCategory, isCrystal ? 1 : 0);
		float deadline = Time.unscaledTime + 6f;
		while (!_doctrineDone && Time.unscaledTime < deadline && MpSession.Connected)
		{
			yield return null;
		}

		SkipNextStoneDecrement = true;
		if (_doctrineDone && _doctrineAccepted)
		{
			ApplyingDoctrine = true;
			try
			{
				DoctrineUpgradeSystem.DoctrineType applyType = (_doctrineResultType != DoctrineUpgradeSystem.DoctrineType.None) ? _doctrineResultType : chosen;
				Interaction_TempleAltar.DoctrineUnlockType = applyType;
				if (!DoctrineUpgradeSystem.GetUnlocked(applyType))
				{
					DoctrineUpgradeSystem.UnlockAbility(applyType);
				}
				if (!isCrystal && _doctrineResultLevel > 0)
				{
					DoctrineUpgradeSystem.SetLevelBySermon(_doctrineResultCategory, _doctrineResultLevel);
				}
				if (!isCrystal && _doctrineResultStones >= 0 && DataManager.Instance != null)
				{
					DataManager.Instance.CompletedDoctrineStones = _doctrineResultStones;
					if (HUDDoctrineStoneCount.Instance != null) HUDDoctrineStoneCount.Instance.UpdateCount();
				}
			}
			finally
			{
				ApplyingDoctrine = false;
			}
		}
		else
		{
			MpSession.Say(_doctrineDone
				? "Скрижаль уже использована или заповедь недоступна."
				: "Нет ответа хоста при выборе заповеди.");
		}
		HUD_Manager.Instance?.Hide(Snap: true, 0);
	}

	private static bool DeclareDoctrineOnHost(DoctrineUpgradeSystem.DoctrineType type, SermonCategory category, bool isCrystal, out int newLevel, out int newStones)
	{
		newLevel = DoctrineUpgradeSystem.GetLevelBySermon(category);
		newStones = DataManager.Instance?.CompletedDoctrineStones ?? 0;
		DataManager data = DataManager.Instance;
		if (data == null || type == DoctrineUpgradeSystem.DoctrineType.None || DoctrineUpgradeSystem.GetUnlocked(type))
		{
			return false;
		}
		if (isCrystal)
		{
			if (Inventory.GetItemQuantity(InventoryItem.ITEM_TYPE.CRYSTAL_DOCTRINE_STONE) <= 0)
			{
				return false;
			}
			if (UpgradeSystem.GetCoolDownNormalised(UpgradeSystem.Type.Ritual_CrystalDoctrine) > 0f)
			{
				return false;
			}
		}
		else
		{
			// Normalize 3 pending fragments if fragment animation hasn't finished yet.
			if (data.CompletedDoctrineStones <= 0 && data.DoctrineCurrentCount >= 3)
			{
				data.DoctrineCurrentCount -= 3;
				data.CompletedDoctrineStones++;
			}
			if (data.CompletedDoctrineStones <= 0)
			{
				return false;
			}
			if (UpgradeSystem.GetCoolDownNormalised(UpgradeSystem.PrimaryRitual1) > 0f)
			{
				return false;
			}
		}

		if (!DoctrineUpgradeSystem.UnlockAbility(type))
		{
			return false;
		}
		Interaction_TempleAltar.DoctrineUnlockType = type;
		if (isCrystal)
		{
			UpgradeSystem.AddCooldown(UpgradeSystem.Type.Ritual_CrystalDoctrine, 1200f);
			Inventory.ChangeItemQuantity(InventoryItem.ITEM_TYPE.CRYSTAL_DOCTRINE_STONE, -1);
			InventorySync.MarkDirty();
		}
		else
		{
			newLevel = DoctrineUpgradeSystem.GetLevelBySermon(category) + 1;
			DoctrineUpgradeSystem.SetLevelBySermon(category, newLevel);
			UpgradeSystem.AddCooldown(UpgradeSystem.PrimaryRitual1, 1200f);
			data.CompletedDoctrineStones = Math.Max(0, data.CompletedDoctrineStones - 1);
			newStones = data.CompletedDoctrineStones;
			try
			{
				PlayerDoctrineStone.OnDecreaseCount?.Invoke();
				if (HUDDoctrineStoneCount.Instance != null) HUDDoctrineStoneCount.Instance.UpdateCount();
			}
			catch { }
		}
		ObjectiveManager.CompleteCustomObjective(Objectives.CustomQuestTypes.DeclareDoctrine);
		if (category == SermonCategory.Winter)
		{
			ObjectiveManager.CompleteCustomObjective(Objectives.CustomQuestTypes.DeclareDoctrine_WINTER);
		}
		try
		{
			foreach (FollowerBrain brain in FollowerBrain.AllBrains)
			{
				brain?.AddThought(Thought.Cult_NewDoctrine);
			}
		}
		catch { }
		Toasts.Show(Tone.Info, "i", $"{MpSession.PeerName} объявил заповедь ({type})");
		MpLog.Info($"shared doctrine stone spent once for {type} (cat={category}, crystal={isCrystal}, stonesLeft={newStones})");
		return true;
	}

	internal static void ClaimDevotion(MonoBehaviour shrine, int count)
	{
		if (count > 0 && shrine != null)
		{
			int structId = 0;
			if (shrine is BuildingShrine bs && bs.StructureBrain?.Data != null) structId = bs.StructureBrain.Data.ID;
			else if (shrine is BuildingShrinePassive bsp && bsp.StructureBrain?.Data != null) structId = bsp.StructureBrain.Data.ID;
			else if (shrine is Interaction_DiscipleCollectionShrine dcs && dcs.StructureBrain?.Data != null) structId = dcs.StructureBrain.Data.ID;
			Request(Op.Shrine, count, shrine.transform.position, structId);
		}
	}

	internal static void RequestGodTear(BuildingShrine shrine)
	{
		if (shrine != null)
		{
			Request(Op.GodTear, 1, shrine.transform.position, shrine.StructureBrain?.Data?.ID ?? 0);
		}
	}

	internal static void ForwardDevotionXp(int amount)
	{
		if (MpSession.IsClient && MpSession.Connected && amount > 0)
		{
			Request(Op.DevotionXp, amount, Vector3.zero);
		}
	}

	internal static void RequestCrownAbility(UpgradeSystem.Type abilityType, int costType, int costAmount)
	{
		if (MpSession.IsClient && MpSession.Connected)
		{
			Request(Op.CrownAbility, ApiParity.ToWire(nameof(UpgradeSystem.Type), (int)abilityType), Vector3.zero, costType, costAmount);
		}
	}

	internal static void RequestFleece(int fleeceId, int costType, int costAmount)
	{
		if (MpSession.IsClient && MpSession.Connected)
		{
			Request(Op.Fleece, fleeceId, Vector3.zero, costType, costAmount);
		}
	}

	internal static void RequestPlayerTreeUpgrade(UpgradeSystem.Type type)
	{
		if (MpSession.IsClient && MpSession.Connected && type != UpgradeSystem.Type.Count)
		{
			Request(Op.PlayerTreeUpgrade, ApiParity.ToWire(nameof(UpgradeSystem.Type), (int)type), Vector3.zero);
		}
	}

	private static bool CollectDevotion(Vector3 point, int count, int structId)
	{
		if (count <= 0 || Slots.Remote == null) return false;
		// 1. Main BuildingShrine
		foreach (var shrine in UnityEngine.Object.FindObjectsOfType<BuildingShrine>())
		{
			if (shrine == null || shrine.StructureBrain?.Data == null) continue;
			bool match = (structId > 0 && shrine.StructureBrain.Data.ID == structId) || (point - shrine.transform.position).sqrMagnitude <= 4f;
			if (!match) continue;
			int grant = Math.Min(count, shrine.StructureBrain.SoulCount);
			if (grant <= 0) return false;
			shrine.StructureBrain.SoulCount -= grant;
			if (GameManager.HasUnlockAvailable() || DataManager.Instance.DeathCatBeaten)
			{
				for (int i = 0; i < grant; i++) Slots.Remote.GetSoul(1);
			}
			else
			{
				Inventory.AddItem(InventoryItem.ITEM_TYPE.BLACK_GOLD, grant);
				InventorySync.MarkDirty();
			}
			shrine.UpdateBar();
			StructureDataSync.ForcePush(shrine.StructureBrain);
			return true;
		}
		// 2. Passive shrines
		foreach (var shrine in UnityEngine.Object.FindObjectsOfType<BuildingShrinePassive>())
		{
			if (shrine == null || shrine.StructureBrain?.Data == null) continue;
			bool match = (structId > 0 && shrine.StructureBrain.Data.ID == structId) || (point - shrine.transform.position).sqrMagnitude <= 4f;
			if (!match) continue;
			int grant = Math.Min(count, shrine.StructureBrain.SoulCount);
			if (grant <= 0) return false;
			shrine.StructureBrain.SoulCount -= grant;
			if (GameManager.HasUnlockAvailable() || DataManager.Instance.DeathCatBeaten)
			{
				for (int i = 0; i < grant; i++) Slots.Remote.GetSoul(1);
			}
			else
			{
				Inventory.AddItem(InventoryItem.ITEM_TYPE.BLACK_GOLD, grant);
				InventorySync.MarkDirty();
			}
			shrine.UpdateBar();
			StructureDataSync.ForcePush(shrine.StructureBrain);
			return true;
		}
		// 3. Disciple collection shrines
		foreach (var shrine in UnityEngine.Object.FindObjectsOfType<Interaction_DiscipleCollectionShrine>())
		{
			if (shrine == null || shrine.StructureBrain?.Data == null) continue;
			bool match = (structId > 0 && shrine.StructureBrain.Data.ID == structId) || (point - shrine.transform.position).sqrMagnitude <= 4f;
			if (!match) continue;
			int grant = Math.Min(count, shrine.StructureBrain.SoulCount);
			if (grant <= 0) return false;
			shrine.StructureBrain.SoulCount -= grant;
			if (GameManager.HasUnlockAvailable() || DataManager.Instance.DeathCatBeaten)
			{
				for (int i = 0; i < grant; i++) Slots.Remote.GetSoul(1);
			}
			else
			{
				Inventory.AddItem(InventoryItem.ITEM_TYPE.BLACK_GOLD, grant);
				InventorySync.MarkDirty();
			}
			StructureDataSync.ForcePush(shrine.StructureBrain);
			return true;
		}
		// 4. Ratau's shrine
		foreach (var shrine in UnityEngine.Object.FindObjectsOfType<Interaction_RatauShrine>())
		{
			if (shrine == null || shrine.StructureBrain?.Data == null) continue;
			if ((point - shrine.transform.position).sqrMagnitude > 4f) continue;
			int grant = Math.Min(count, shrine.StructureBrain.SoulCount);
			if (grant <= 0) return false;
			shrine.StructureBrain.SoulCount -= grant;
			for (int i = 0; i < grant; i++) Slots.Remote.GetSoul(1);
			StructureDataSync.ForcePush(shrine.StructureBrain);
			return true;
		}
		return false;
	}

	internal static bool CollectStone(Interaction_DoctrineStone stone)
	{
		if (stone == null) return true;
		EnsureDoctrineStone(PlayerFarming.Instance);
		EnsureDoctrineStone(Slots.Local);
		if (!MpSession.Connected) return true;
		if (!Collected.Add(stone.GetInstanceID())) return false;
		Vector3 point = stone.transform.position;
		if (MpSession.IsClient)
		{
			Request(Op.Stone, 0, point);
			// Invoke room callback if any (e.g. door unlock) without mutating local stone counters;
			// Host's CultBalance will sync the exact shared fragment/stone counters.
			try { stone.Callback?.Invoke(); } catch { }
			UnityEngine.Object.Destroy(stone.gameObject);
			return false;
		}
		SendResult(0, Op.Stone, true, point);
		return true;
	}

	private static Interaction_DoctrineStone NearestStone(Vector3 point, bool allowRoomFallback)
	{
		Interaction_DoctrineStone best = null;
		float distance = 6.25f; // 2.5u primary radius
		foreach (var stone in Interaction_DoctrineStone.DoctrineStones)
		{
			if (stone == null || !stone.isActiveAndEnabled || Collected.Contains(stone.GetInstanceID())) continue;
			float d = (stone.transform.position - point).sqrMagnitude;
			if (d > distance) continue;
			distance = d;
			best = stone;
		}
		if (best != null || !allowRoomFallback)
		{
			return best;
		}
		// Fallback for MagnetToPlayer() stones that drifted toward opposite players on Host vs Guest!
		float bestAny = float.MaxValue;
		foreach (var stone in Interaction_DoctrineStone.DoctrineStones)
		{
			if (stone == null || !stone.isActiveAndEnabled || Collected.Contains(stone.GetInstanceID())) continue;
			float d = (stone.transform.position - point).sqrMagnitude;
			if (d < bestAny)
			{
				bestAny = d;
				best = stone;
			}
		}
		return best;
	}

	private static void Receive(NetReader reader)
	{
		if (!MpSession.IsHost || !MpSession.Connected) return;
		uint epoch = reader.ReadUInt(), id = reader.ReadUInt();
		Op op = (Op)reader.ReadByte();
		int value = reader.ReadInt();
		Vector3 point = reader.ReadVector3();
		int arg1 = reader.Remaining >= 4 ? reader.ReadInt() : 0;
		int arg2 = reader.Remaining >= 4 ? reader.ReadInt() : 0;
		if (id <= _received) return;
		_received = id;

		bool accepted = false;
		int r0 = value, r1 = -1, r2 = -1, r3 = -1;
		bool epochOk = epoch == MpSession.RoomEpoch && !MMTransition.IsPlaying;

		switch (op)
		{
			case Op.Upgrade:
				if (epochOk && PlayerFarming.Location == FollowerLocation.Base && !RitualSync.Active)
				{
					var uType = (UpgradeSystem.Type)ApiParity.FromWire(nameof(UpgradeSystem.Type), value);
					accepted = BuyOnHost(uType);
					if (DataManager.Instance != null)
					{
						r0 = value;
						r1 = DataManager.Instance.AbilityPoints;
						r2 = (int)DataManager.Instance.CurrentUpgradeTreeTier;
						r3 = (int)DataManager.Instance.DLCCurrentUpgradeTreeTier;
					}
				}
				break;
			case Op.Shrine:
				if (epochOk)
				{
					accepted = CollectDevotion(point, value, arg1);
				}
				break;
			case Op.Stone:
				if (epochOk)
				{
					var stone = NearestStone(point, allowRoomFallback: true);
					PlayerFarming actor = Slots.Local; // Always Lamb (valid PlayerDoctrineStone — NEVER NRE!)
					if (stone != null && actor != null && actor.state != null)
					{
						EnsureDoctrineStone(actor);
						stone.OnInteract(actor.state);
						accepted = true;
					}
				}
				break;
			case Op.Doctrine:
				if (epochOk && (PlayerFarming.Location == FollowerLocation.Church || PlayerFarming.Location == FollowerLocation.Base))
				{
					var dType = (DoctrineUpgradeSystem.DoctrineType)value;
					var cat = (SermonCategory)arg1;
					bool isCrystal = arg2 != 0;
					accepted = DeclareDoctrineOnHost(dType, cat, isCrystal, out int newLvl, out int newStones);
					r0 = value;
					r1 = arg1;
					r2 = newLvl;
					r3 = newStones;
				}
				break;
			case Op.GodTear:
				if (epochOk && DataManager.Instance != null && DataManager.Instance.DeathCatBeaten && UpgradeSystem.AbilityPoints > 0)
				{
					UpgradeSystem.AbilityPoints--;
					Inventory.AddItem(InventoryItem.ITEM_TYPE.GOD_TEAR, 1);
					InventorySync.MarkDirty();
					accepted = true;
				}
				break;
			case Op.DevotionXp:
				if (value > 0 && Slots.Local != null && (GameManager.HasUnlockAvailable() || (DataManager.Instance != null && DataManager.Instance.DeathCatBeaten)))
				{
					Slots.Local.GetXP(value);
					accepted = true;
				}
				break;
			case Op.CrownAbility:
				if (epochOk && DataManager.Instance != null)
				{
					var ability = (UpgradeSystem.Type)ApiParity.FromWire(nameof(UpgradeSystem.Type), value);
					if (!UpgradeSystem.GetUnlocked(ability) && (arg2 <= 0 || Inventory.GetItemQuantity(arg1) >= arg2))
					{
						if (arg2 > 0) Inventory.ChangeItemQuantity(arg1, -arg2);
						if (UpgradeSystem.UnlockAbility(ability))
						{
							InventorySync.MarkDirty();
							Toasts.Show(Tone.Info, "i", $"{MpSession.PeerName} открыл способность короны ({ability})");
							accepted = true;
						}
					}
				}
				break;
			case Op.Fleece:
				if (epochOk && DataManager.Instance != null)
				{
					if (!DataManager.Instance.UnlockedFleeces.Contains(value) && (arg2 <= 0 || Inventory.GetItemQuantity(arg1) >= arg2))
					{
						if (arg2 > 0) Inventory.ChangeItemQuantity(arg1, -arg2);
						DataManager.Instance.UnlockedFleeces.Add(value);
						InventorySync.MarkDirty();
						Toasts.Show(Tone.Info, "i", $"{MpSession.PeerName} открыл руно #{value}");
						accepted = true;
					}
				}
				break;
			case Op.PlayerTreeUpgrade:
				if (epochOk && DataManager.Instance != null)
				{
					var pUpgrade = (UpgradeSystem.Type)ApiParity.FromWire(nameof(UpgradeSystem.Type), value);
					if (pUpgrade != UpgradeSystem.Type.Count && !UpgradeSystem.GetUnlocked(pUpgrade))
					{
						if (UpgradeSystem.UnlockAbility(pUpgrade))
						{
							DataManager.Instance.MostRecentPlayerTreeUpgrade = pUpgrade;
							DoctrineUpgradeSystem.SetXPBySermon(SermonCategory.PlayerUpgrade, 0f);
							DataManager.Instance.Doctrine_PlayerUpgrade_Level++;
							Toasts.Show(Tone.Info, "i", $"{MpSession.PeerName} открыл улучшение проповеди ({pUpgrade})");
							accepted = true;
							r0 = value;
						}
					}
				}
				break;
		}

		Publish(true);
		if (op == Op.Upgrade || op == Op.Doctrine || op == Op.CrownAbility || op == Op.Fleece || op == Op.PlayerTreeUpgrade)
		{
			ProgressSync.RefreshUpgrades();
			ProgressSync.PushNow();
			SendResult(id, op, accepted, point, r0, r1, r2, r3);
		}
	}

	private static void SendResult(uint id, Op op, bool accepted, Vector3 point, int r0 = 0, int r1 = -1, int r2 = -1, int r3 = -1)
	{
		MpSession.Send(MsgId.CultResult, w =>
		{
			w.WriteUInt(MpSession.RoomEpoch);
			w.WriteUInt(id);
			w.WriteByte((byte)op);
			w.WriteBool(accepted);
			w.WriteVector3(point);
			w.WriteInt(r0);
			w.WriteInt(r1);
			w.WriteInt(r2);
			w.WriteInt(r3);
		}, reliable: true);
	}

	private static void Result(NetReader reader)
	{
		if (!MpSession.IsClient || !MpSession.Connected) return;
		uint epoch = reader.ReadUInt(), id = reader.ReadUInt();
		Op op = (Op)reader.ReadByte();
		bool accepted = reader.ReadBool();
		Vector3 point = reader.ReadVector3();
		int r0 = reader.Remaining >= 4 ? reader.ReadInt() : 0;
		int r1 = reader.Remaining >= 4 ? reader.ReadInt() : -1;
		int r2 = reader.Remaining >= 4 ? reader.ReadInt() : -1;
		int r3 = reader.Remaining >= 4 ? reader.ReadInt() : -1;
		if (epoch != MpSession.RoomEpoch) return;

		if (op == Op.Upgrade && id == _pending)
		{
			var uType = accepted ? (UpgradeSystem.Type)ApiParity.FromWire(nameof(UpgradeSystem.Type), r0) : UpgradeSystem.Type.Count;
			EndPurchase(accepted, uType, r1, r2, r3);
			if (!accepted) MpSession.Say("Улучшение уже открыто или недоступно. Очко не списано.");
		}
		else if (op == Op.Stone)
		{
			var stone = NearestStone(point, allowRoomFallback: true);
			if (stone != null && Collected.Add(stone.GetInstanceID()))
			{
				try { stone.Callback?.Invoke(); } catch { }
				UnityEngine.Object.Destroy(stone.gameObject);
			}
		}
		else if (op == Op.Doctrine && id == _pendingDoctrineReq)
		{
			_doctrineAccepted = accepted;
			_doctrineResultType = (DoctrineUpgradeSystem.DoctrineType)r0;
			_doctrineResultCategory = (SermonCategory)r1;
			_doctrineResultLevel = r2;
			_doctrineResultStones = r3;
			_doctrineDone = true;
		}
		else if (op == Op.CrownAbility && accepted)
		{
			var ability = (UpgradeSystem.Type)ApiParity.FromWire(nameof(UpgradeSystem.Type), r0);
			ApplyingUpgrade = true;
			try
			{
				if (DataManager.Instance != null && !DataManager.Instance.UnlockedUpgrades.Contains(ability))
				{
					DataManager.Instance.UnlockedUpgrades.Add(ability);
				}
				try { UpgradeSystem.OnAbilityUnlocked?.Invoke(ability); } catch { }
			}
			finally
			{
				ApplyingUpgrade = false;
			}
		}
		else if (op == Op.Fleece && accepted && DataManager.Instance != null)
		{
			if (!DataManager.Instance.UnlockedFleeces.Contains(r0))
			{
				DataManager.Instance.UnlockedFleeces.Add(r0);
			}
		}
	}
}
