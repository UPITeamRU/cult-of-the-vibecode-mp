using System.Collections;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using HarmonyLib;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

// RelicsUnlockRoom.OnPickUpRelic is a local UnityEvent. Mirroring a claimed
// podium does not call that event or the end-of-dialogue callback on the peer.
[HarmonyPatch]
internal static class RelicLessonSync
{
	private enum Phase : byte { None, Started, Used, Charge }
	private static RelicRoomManager _room;
	private static uint _epoch;
	private static Phase _local, _peer;
	private static RelicType _peerRelic;
	private static float _lastCharge = -1f;
	private static float _nextCharge;

	internal static void Register()
	{
		MpSession.Register(MsgId.RelicLesson, Receive);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += Reset;
	}

	private static void Reset()
	{
		_room = null;
		_epoch = 0;
		_local = _peer = Phase.None;
		_peerRelic = RelicType.None;
		_lastCharge = -1f;
		_nextCharge = 0f;
	}

	private static bool Enter(RelicRoomManager room)
	{
		if (room == null || !room.isActiveAndEnabled || !MpSession.Connected)
			return false;
		if (_epoch != MpSession.RoomEpoch || (_room != null && room != _room))
		{
			Reset();
			_epoch = MpSession.RoomEpoch;
		}
		_room = room;
		return true;
	}

	private static void Send(Phase phase)
	{
		var relic = Slots.Local?.playerRelic?.CurrentRelic;
		MpSession.Send(MsgId.RelicLesson, w =>
		{
			w.WriteUInt(_epoch);
			w.WriteByte((byte)phase);
			w.WriteInt((int)(relic != null ? relic.RelicType : RelicType.None));
		}, reliable: true);
	}

	private static void Receive(NetReader reader)
	{
		uint epoch = reader.ReadUInt();
		Phase phase = (Phase)reader.ReadByte();
		RelicType type = (RelicType)reader.ReadInt();
		if (phase == Phase.Charge)
		{
			float fraction = reader.ReadFloat();
			if (!MpSession.IsClient || epoch != MpSession.RoomEpoch || _epoch != epoch || _room == null ||
				_local != Phase.Started || !(fraction >= 0f && fraction <= 1f))
				return;
			var local = Slots.Local?.playerRelic;
			if (local != null && local.CurrentRelic != null && local.CurrentRelic.RelicType == type)
				local.ChargedAmount = local.RequiredChargeAmount * fraction;
			return;
		}
		if (epoch != MpSession.RoomEpoch || (phase != Phase.Started && phase != Phase.Used))
			return;
		// A reliable message may arrive between changing the room epoch
		// and Awake on the slower peer. Bind it to the manager in Tick.
		if (_epoch != epoch)
		{
			Reset();
			_epoch = epoch;
		}
		if (phase <= _peer)
			return;
		_peer = phase;
		if (type != RelicType.None)
			_peerRelic = type;
	}

	private static void Tick()
	{
		if (!MpSession.Connected || _epoch != MpSession.RoomEpoch ||
			MMTransition.IsPlaying || MMConversation.isPlaying || DungeonSync.IsGuestTransitioning ||
			Slots.Remote == null || Slots.Local == null || Time.timeScale <= 0f)
			return;
		if (_room == null && (_peer == Phase.None || !Enter(RelicRoomManager.Instance)))
			return;
		if (!_room.isActiveAndEnabled || RelicRoomManager.Instance != _room)
			return;
		var remote = Slots.Remote.playerRelic;
		if (remote == null || DataManager.Instance == null)
			return;
		// Health.DealDamage runs on the host. That is also where the goat's
		// damage charges its relic, so return that charge to its actual owner.
		if (MpSession.IsHost && _local == Phase.Started && _peer == Phase.Started &&
			remote.CurrentRelic != null && Time.unscaledTime >= _nextCharge && remote.RequiredChargeAmount > 0f)
		{
			_nextCharge = Time.unscaledTime + 0.15f;
			float fraction = Mathf.Clamp01(remote.ChargedAmount / remote.RequiredChargeAmount);
			if (fraction != _lastCharge)
			{
				_lastCharge = fraction;
				MpSession.Send(MsgId.RelicLesson, w =>
				{
					w.WriteUInt(_epoch);
					w.WriteByte((byte)Phase.Charge);
					w.WriteInt((int)remote.CurrentRelic.RelicType);
					w.WriteFloat(fraction);
				}, reliable: true);
			}
		}
		if (_peer <= _local)
			return;
		if (_local == Phase.None)
		{
			if (!DataManager.Instance.OnboardedRelics)
			{
				// The opening UnityEvent can also be local. Let the native
				// lesson set its flags and unlocks before starting the fight.
				var intro = Object.FindObjectOfType<RelicsUnlockRoom>();
				if (intro != null && intro.isActiveAndEnabled)
					intro.ConversationCallback();
				return;
			}
			if (remote.CurrentRelic == null && _peerRelic != RelicType.None)
			{
				var data = EquipmentManager.GetRelicData(_peerRelic);
				if (data != null)
					remote.EquipRelic(data, false, true);
			}
			_room.SpawnEnemyAndRechargeRelic();
		}
		if (_local == Phase.Started && _peer == Phase.Used)
			_room.PlayerRelic_OnRelicUsed(remote.CurrentRelic, Slots.Remote);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(RelicRoomManager), "SpawnEnemyAndRechargeRelic")]
	private static bool BeginOnce(RelicRoomManager __instance)
	{
		if (!Enter(__instance))
			return true;
		if (_local != Phase.None)
			return false;
		_local = Phase.Started;
		Send(_local);
		MpLog.Info($"relic lesson started in room {_epoch}, host controls waves");
		return true;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(RelicRoomManager), "SpawnEnemyIE")]
	private static bool OnlyHostSpawns(ref IEnumerator __result)
	{
		if (!MpSession.Connected || !MpSession.IsClient)
			return true;
		__result = Empty();
		return false;
	}

	private static IEnumerator Empty() { yield break; }

	[HarmonyPrefix]
	[HarmonyPatch(typeof(RelicRoomManager), "PlayerRelic_OnRelicUsed")]
	private static bool UsedOnce(RelicRoomManager __instance)
	{
		if (!Enter(__instance))
			return true;
		if (_local != Phase.Started)
			return false;
		_local = Phase.Used;
		Send(_local);
		return true;
	}

	// Only the host kills the wave and initiates the closing conversation.
	// Undo the local tutorial modifiers without dealing damage to puppets.
	[HarmonyPrefix]
	[HarmonyPatch(typeof(RelicRoomManager), "CompletedIE")]
	private static bool MirrorCompletion(RelicRoomManager __instance, ref IEnumerator __result)
	{
		if (!MpSession.IsClient || !MpSession.Connected)
			return true;
		__result = FinishLocal(__instance);
		return false;
	}

	private static IEnumerator FinishLocal(RelicRoomManager room)
	{
		foreach (var player in PlayerFarming.players)
			if (player != null && player.playerRelic != null && player.playerRelic.CurrentRelic != null)
				player.playerRelic.CurrentRelic.DamageRequiredToCharge *= 5f;
		room.controlsHUD.alpha = 0f;
		yield return new WaitForSeconds(2f);
		if (room == null || room != _room || _epoch != MpSession.RoomEpoch)
			yield break;
		foreach (var player in PlayerFarming.players)
			if (player != null && player.health != null)
				player.health.untouchable = false;
		PlayerReturnToBase.Disabled = false;
		room.relicBook.Interactable = true;
		room.relicBook.SecondaryInteractable = true;
		room.MakeEffigiesEnemies(true);
	}
}
