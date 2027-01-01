using System;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using HarmonyLib;
using MMBiomeGeneration;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class PodiumSync
{
	internal const byte ActionClaimed = 0;

	internal const byte ActionRerollRequest = 1;

	internal const byte ActionContentSync = 2;

	private static readonly MethodInfo OnPlayerJoinedMethod = AccessTools.Method(typeof(Interaction_WeaponSelectionPodium), "OnPlayerJoined");

	private static readonly MethodInfo TryToOpenDoorsMethod = AccessTools.Method(typeof(Interaction_WeaponSelectionPodium), "TryToOpenDoors");

	internal static bool Replaying;
	private static (uint epoch, Vector3 pos, bool coop, bool twin, float until)? _pendingRelic;

	public static void Register()
	{
		MpSession.Register(MsgId.PodiumTaken, OnLegacyTaken);
		MpSession.Register(MsgId.PodiumState, OnPodiumState);
		MpSession.OnTick += RetryRelic;
		MpSession.OnStopped += () => _pendingRelic = null;
	}

	private static void RetryRelic()
	{
		if (!_pendingRelic.HasValue)
			return;
		var claim = _pendingRelic.Value;
		if (claim.epoch != MpSession.RoomEpoch || !MpSession.Connected || Time.unscaledTime > claim.until)
		{
			_pendingRelic = null;
			return;
		}
		var podium = FindPodium(claim.pos, Interaction_WeaponSelectionPodium.Types.Relic, claim.coop, claim.twin);
		if (podium == null)
			return;
		_pendingRelic = null;
		MarkTaken(podium);
	}

	private static (int floor, int x, int y) CurrentRoom()
	{
		BiomeRoom room = BiomeGenerator.Instance != null ? BiomeGenerator.Instance.CurrentRoom : null;
		return (GameManager.CurrentDungeonFloor, room?.x ?? 0, room?.y ?? 0);
	}

	/// <summary>
	/// BUG-09 / BUG-12: Ensure Floor 1 CoopPodium always activates when CoopActive in a connected session
	/// so Guest Goat ALWAYS gets a dedicated entrance weapon &amp; curse podium and Floor 1 doors never lock.
	/// </summary>
	public static void BeforePodiumEnable(Interaction_WeaponSelectionPodium podium)
	{
		if (MpSession.Connected && podium != null && podium.CoopPodium != null && podium.initialDungeonEnter)
		{
			CoopManager.CoopActive = true;
		}
	}

	public static void AfterPodiumEnable(Interaction_WeaponSelectionPodium podium)
	{
		if (!MpSession.Connected || podium == null)
		{
			return;
		}
		if (podium.CoopPodium != null && podium.initialDungeonEnter && !podium.CoopPodium.gameObject.activeSelf && !podium.CoopPodium.WeaponTaken && podium.CoopPodium.Type != Interaction_WeaponSelectionPodium.Types.Relic && !PlayerFleeceManager.FleeceSwapsWeaponForCurse())
		{
			try
			{
				CoopManager.CoopActive = true;
				OnPlayerJoinedMethod?.Invoke(podium, null);
				MpLog.Info($"activated Floor 1 CoopPodium for {podium.Type} at {podium.transform.position}");
			}
			catch (Exception ex)
			{
				MpLog.Warn("activating Floor 1 CoopPodium: " + ex.Message);
			}
		}
		if (MpSession.IsHost && IsTwin(podium) && (podium.TypeOfWeapon != EquipmentType.None || podium.TypeOfRelic != RelicType.None))
		{
			SendPodiumState(ActionContentSync, podium, 0);
		}
	}

	public static bool IsTwin(Interaction_WeaponSelectionPodium podium)
	{
		if (podium == null)
		{
			return false;
		}
		return podium.CoopPodium != null || podium.isCoopPodium || podium.TwinPodium != null || podium.initialDungeonEnter;
	}

	public static void LocalTook(Interaction_WeaponSelectionPodium podium, StateMachine state)
	{
		if (!MpSession.Connected || InteractSync.Replaying || Replaying || podium == null || !podium.activated)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		if (local == null || state == null || state.gameObject != local.gameObject)
		{
			return;
		}
		byte actorSlot = (byte)(local.isLamb ? 0 : 1);
		SendPodiumState(ActionClaimed, podium, actorSlot);
	}

	public static void GuestRequestReroll(Interaction_WeaponSelectionPodium podium)
	{
		if (!MpSession.IsClient || !MpSession.Connected || podium == null)
		{
			return;
		}
		SendPodiumState(ActionRerollRequest, podium, 1);
		MpLog.Info($"requested host reroll for {podium.Type} podium at {podium.transform.position}");
	}

	public static void SendPodiumState(byte action, Interaction_WeaponSelectionPodium podium, byte actorSlot)
	{
		if (podium == null || !MpSession.Connected)
		{
			return;
		}
		(int floor, int x, int y) room = CurrentRoom();
		uint epoch = MpSession.RoomEpoch;
		Vector3 pos = podium.transform.position;
		byte podiumType = (byte)podium.Type;
		bool isCoop = podium.isCoopPodium;
		bool isTwin = IsTwin(podium);
		int equipType = (int)podium.TypeOfWeapon;
		int equipLevel = podium.WeaponLevel;
		int relicType = (int)podium.TypeOfRelic;
		MpSession.Send(MsgId.PodiumState, (NetWriter w) =>
		{
			w.WriteByte(action);
			w.WriteUInt(epoch);
			w.WriteInt(room.floor);
			w.WriteInt(room.x);
			w.WriteInt(room.y);
			w.WriteVector3(pos);
			w.WriteByte(podiumType);
			w.WriteBool(isCoop);
			w.WriteBool(isTwin);
			w.WriteByte(actorSlot);
			w.WriteInt(equipType);
			w.WriteInt(equipLevel);
			w.WriteInt(relicType);
		}, reliable: true);
	}

	private static void OnPodiumState(NetReader reader)
	{
		byte action = reader.ReadByte();
		uint epoch = reader.ReadUInt();
		int floor = reader.ReadInt();
		int x = reader.ReadInt();
		int y = reader.ReadInt();
		Vector3 pos = reader.ReadVector3();
		Interaction_WeaponSelectionPodium.Types podiumType = (Interaction_WeaponSelectionPodium.Types)reader.ReadByte();
		bool isCoop = reader.ReadBool();
		bool isTwin = reader.ReadBool();
		byte actorSlot = reader.ReadByte();
		EquipmentType equipType = (EquipmentType)reader.ReadInt();
		int equipLevel = reader.ReadInt();
		RelicType relicType = (RelicType)reader.ReadInt();

		if (!MpSession.Connected)
		{
			return;
		}
		(int floor, int x, int y) cur = CurrentRoom();
		if (floor != cur.floor || x != cur.x || y != cur.y)
		{
			return;
		}
		if (epoch != 0u && MpSession.RoomEpoch != epoch)
		{
			return;
		}

		Interaction_WeaponSelectionPodium podium = FindPodium(pos, podiumType, isCoop, isTwin);

		if (action == ActionRerollRequest)
		{
			if (!MpSession.IsHost || podium == null || podium.activated || !podium.AllowResummonWeapon)
			{
				return;
			}
			PlayerFarming remote = Slots.Remote;
			if (remote == null || remote.state == null)
			{
				return;
			}
			Replaying = true;
			try
			{
				podium.OnSecondaryInteract(remote.state);
				MpLog.Info($"rerolled {podium.Type} podium at {podium.transform.position} for {MpSession.PeerName}");
			}
			catch (Exception ex)
			{
				MpLog.Warn("rerolling podium for guest: " + ex.Message);
			}
			finally
			{
				Replaying = false;
			}
			return;
		}

		if (action == ActionContentSync)
		{
			if (!MpSession.IsClient || podium == null || podium.activated || podium.WeaponTaken)
			{
				return;
			}
			ApplyContent(podium, podiumType, equipType, equipLevel, relicType);
			return;
		}

		// ActionClaimed: close the exact claimed podium, mirror TwinPodium exclusivity,
		// mirror loadout onto Slots.Remote, and run TryToOpenDoors() so Floor 1 doors unlock!
		if (podium != null)
		{
			if (podium.TwinPodium != null)
			{
				if (actorSlot == 0)
				{
					podium.TwinPodium.GoatOnly = true;
					podium.TwinPodium.LambOnly = false;
				}
				else
				{
					podium.TwinPodium.LambOnly = true;
					podium.TwinPodium.GoatOnly = false;
				}
			}
			if (isTwin || SharedRewards.On || (podiumType == Interaction_WeaponSelectionPodium.Types.Relic && RelicRoomManager.Instance != null))
			{
				MarkTaken(podium);
				MpLog.Info($"{MpSession.PeerName} claimed {podiumType} podium (coop={isCoop}) at {podium.transform.position}; closed here");
			}
		}
		else
		{
			if (podiumType == Interaction_WeaponSelectionPodium.Types.Relic &&
				(isTwin || SharedRewards.On || RelicRoomManager.Instance != null))
				_pendingRelic = (MpSession.RoomEpoch, pos, isCoop, isTwin, Time.unscaledTime + 30f);
			else
				MpLog.Info($"{MpSession.PeerName} claimed {podiumType} podium at {pos}; no matching active podium here");
		}

		MirrorPeerLoadout(podiumType, equipType, equipLevel, relicType);
		TryOpenAllFloor1Doors();
	}

	private static void MirrorPeerLoadout(Interaction_WeaponSelectionPodium.Types podiumType, EquipmentType equipType, int equipLevel, RelicType relicType)
	{
		PlayerFarming remote = Slots.Remote;
		if (remote == null)
		{
			return;
		}
		Replaying = true;
		try
		{
			if (podiumType == Interaction_WeaponSelectionPodium.Types.Weapon && equipType != EquipmentType.None && remote.playerWeapon != null)
			{
				remote.playerWeapon.SetWeapon(equipType, Mathf.Max(1, equipLevel));
			}
			else if (podiumType == Interaction_WeaponSelectionPodium.Types.Curse && equipType != EquipmentType.None && remote.playerSpells != null)
			{
				remote.playerSpells.SetSpell(equipType, Mathf.Max(1, equipLevel));
			}
			else if (podiumType == Interaction_WeaponSelectionPodium.Types.Relic && relicType != RelicType.None && remote.playerRelic != null)
			{
				RelicData data = EquipmentManager.GetRelicData(relicType);
				if (data != null)
				{
					bool lesson = RelicRoomManager.Instance != null && RelicRoomManager.Instance.RelicUsedCount == 0 &&
						UnityEngine.Object.FindObjectOfType<RelicsUnlockRoom>() != null;
					remote.playerRelic.EquipRelic(data, !lesson, true);
				}
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("mirroring peer podium loadout: " + ex.Message);
		}
		finally
		{
			Replaying = false;
		}
	}

	internal static void TryOpenAllFloor1Doors()
	{
		if (GameManager.CurrentDungeonFloor > 1 || Interaction_WeaponSelectionPodium.Podiums == null)
		{
			return;
		}
		foreach (Interaction_WeaponSelectionPodium p in new List<Interaction_WeaponSelectionPodium>(Interaction_WeaponSelectionPodium.Podiums))
		{
			if (p != null)
			{
				try
				{
					TryToOpenDoorsMethod?.Invoke(p, null);
				}
				catch
				{
				}
				break;
			}
		}
	}

	internal static Interaction_WeaponSelectionPodium FindPodium(Vector3 pos, Interaction_WeaponSelectionPodium.Types podiumType, bool isCoop, bool isTwin)
	{
		List<Interaction_WeaponSelectionPodium> all = Interaction_WeaponSelectionPodium.Podiums;
		if (all == null || all.Count == 0)
		{
			return null;
		}

		// Tier 1: Exact twin match (type + isCoopPodium), breaking ties by nearest within 3.0u (handles +/-1.5u twin DOLocalMove)
		if (isTwin)
		{
			Interaction_WeaponSelectionPodium bestTwin = null;
			float bestSq = 9f;
			foreach (Interaction_WeaponSelectionPodium p in all)
			{
				if (p == null || !IsTwin(p) || p.Type != podiumType || p.isCoopPodium != isCoop)
				{
					continue;
				}
				float dSq = (p.transform.position - pos).sqrMagnitude;
				if (dSq < bestSq)
				{
					bestSq = dSq;
					bestTwin = p;
				}
			}
			if (bestTwin != null)
			{
				return bestTwin;
			}
			// Fallback twin match by type + isCoop anywhere in room
			foreach (Interaction_WeaponSelectionPodium p in all)
			{
				if (p != null && IsTwin(p) && p.Type == podiumType && p.isCoopPodium == isCoop)
				{
					return p;
				}
			}
		}

		// Tier 2: Matching podiumType within 1.5u
		Interaction_WeaponSelectionPodium bestTyped = null;
		float bestTypedSq = 2.25f;
		foreach (Interaction_WeaponSelectionPodium p in all)
		{
			if (p == null || p.Type != podiumType)
			{
				continue;
			}
			float dSq = (p.transform.position - pos).sqrMagnitude;
			if (dSq < bestTypedSq)
			{
				bestTypedSq = dSq;
				bestTyped = p;
			}
		}
		if (bestTyped != null)
		{
			return bestTyped;
		}

		// RelicRoomManager moves its pedestal after the conversation. Never
		// consume a neighbouring weapon just because it is closer.
		if (podiumType == Interaction_WeaponSelectionPodium.Types.Relic)
		{
			if (RelicRoomManager.Instance != null)
			{
				foreach (var podium in RelicRoomManager.Instance.podiums)
					if (podium != null && podium.isActiveAndEnabled && podium.Type == podiumType &&
						podium.isCoopPodium == isCoop && Vector2.Distance(podium.transform.position, pos) <= 0.6f)
						return podium;
			}
			return null;
		}
		// Tier 3: Nearest unactivated podium within 1.5u regardless of type
		Interaction_WeaponSelectionPodium bestAny = null;
		float bestAnySq = 2.25f;
		foreach (Interaction_WeaponSelectionPodium p in all)
		{
			if (p == null || p.activated)
			{
				continue;
			}
			float dSq = (p.transform.position - pos).sqrMagnitude;
			if (dSq < bestAnySq)
			{
				bestAnySq = dSq;
				bestAny = p;
			}
		}
		return bestAny;
	}

	private static void ApplyContent(Interaction_WeaponSelectionPodium podium, Interaction_WeaponSelectionPodium.Types type, EquipmentType equip, int level, RelicType relic)
	{
		Replaying = true;
		try
		{
			if (type == Interaction_WeaponSelectionPodium.Types.Relic)
			{
				podium.ForceSetRelic(relic);
				podium.TypeOfRelic = relic;
				podium.TypeOfWeapon = EquipmentType.None;
			}
			else
			{
				podium.Type = type;
				podium.TypeOfRelic = RelicType.None;
				podium.TypeOfWeapon = equip;
				if (podium.IconSpriteRenderer != null)
				{
					podium.IconSpriteRenderer.material = (type == Interaction_WeaponSelectionPodium.Types.Curse) ? podium.CurseMaterial : podium.WeaponMaterial;
				}
			}
			podium.WeaponLevel = level;
			if (podium.IconSpriteRenderer != null)
			{
				podium.IconSpriteRenderer.sprite = podium.GetIcon();
			}
			podium.CheckWeaponLevel();
		}
		catch (Exception ex)
		{
			MpLog.Warn("syncing twin podium content: " + ex.Message);
		}
		finally
		{
			Replaying = false;
		}
	}

	private static void OnLegacyTaken(NetReader reader)
	{
		bool isHost = MpSession.IsHost;
		int num = 0;
		foreach (Interaction_WeaponSelectionPodium item in new List<Interaction_WeaponSelectionPodium>(Interaction_WeaponSelectionPodium.Podiums))
		{
			if (!(item == null) && !item.activated && (isHost ? item.GoatOnly : item.LambOnly))
			{
				MarkTaken(item);
				num++;
			}
		}
		MpLog.Info($"{MpSession.PeerName} took a podium (legacy); {num} podium(s) closed here");
	}

	internal static void MarkTaken(Interaction_WeaponSelectionPodium podium)
	{
		try
		{
			podium.activated = true;
			podium.WeaponTaken = true;
			podium.Interactable = false;
			if (podium.Lighting != null)
			{
				podium.Lighting.SetActive(value: false);
			}
			if (podium.IconSpriteRenderer != null)
			{
				podium.IconSpriteRenderer.enabled = false;
			}
			if (podium.weaponBetterIcon != null)
			{
				podium.weaponBetterIcon.enabled = false;
			}
			if (podium.podiumOn != null)
			{
				podium.podiumOn.SetActive(value: false);
			}
			if (podium.podiumOff != null)
			{
				podium.podiumOff.SetActive(value: true);
			}
			if (podium.particleEffect != null)
			{
				podium.particleEffect.Stop();
			}
			if (podium.AvailableGoop != null)
			{
				podium.AvailableGoop.Play("Hide");
			}
			podium.enabled = false;
		}
		catch (Exception ex)
		{
			MpLog.Warn("marking a podium as taken: " + ex.Message);
		}
	}
}
