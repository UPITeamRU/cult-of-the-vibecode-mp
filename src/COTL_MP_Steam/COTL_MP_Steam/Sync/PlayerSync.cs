using System;
using System.Collections;
using System.Collections.Generic;
using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using MMTools;
using Spine;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class PlayerSync
{
	private const float SnapshotInterval = 1f / 60f;
	private const float MaxWalkOrderSeconds = 4f;

	private static float _nextSnapshot;
	private static float _nextPartyCheck;
	private static uint _sendSeq;
	private static Vector3 _lastSentPos;
	private static double _lastSentTime;
	private static bool _hasLastSent;

	private static PlayerFarming _puppetOwner;
	private static readonly List<PlayerFarming> TickRemotes = new List<PlayerFarming>(PartySlots.MaxSupportedPlayers - 1);
	private static readonly PlayerFarming[] _puppetOwners = new PlayerFarming[PartySlots.MaxSupportedPlayers - 1];
	private static bool _restoreLocalAfterJoin;

	internal static bool Replaying;

	private const float OrphanSeconds = 2f;

	private static float _actionSince = -1f;

	private static Interaction _driver;

	private static GameObject _lookAnchor;
	private static uint? _sentWalkEpoch;
	private static uint _walkGeneration;

	private static readonly (SnapshotSample sample, EquipmentType weapon, int weaponLevel,
		EquipmentType curse, int curseLevel, bool invincible, bool untouchable, float ammo)?[]
		Buffered = new (SnapshotSample, EquipmentType, int, EquipmentType, int, bool, bool, float)?[PartySlots.MaxSupportedPlayers];

	public static void Register()
	{
		MpSession.Register(MsgId.PlayerSnapshot, (RemotePeer peer, NetReader reader) => OnSnapshot(peer, reader));
		MpSession.Register(MsgId.PlayerAnimation, (RemotePeer peer, NetReader reader) => OnAnimation(peer, reader));
		MpSession.Register(MsgId.PlayerGoTo, OnGoTo);
		MpSession.Register(MsgId.PlayerSnapshotRelayed, OnSnapshotRelayed);
		MpSession.Register(MsgId.PlayerAnimationRelayed, OnAnimationRelayed);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += Release;
		MpSession.OnStopped += PartyArrival.Reset;
		FlightRecorder.GetRemotePuppetTelemetry = GetRemotePuppetTelemetry;
	}

	private static (Vector3 target, Vector2 velocity) GetRemotePuppetTelemetry()
	{
		PlayerFarming remote = Slots.Remote;
		if (remote == null)
		{
			return (Vector3.zero, Vector2.zero);
		}
		PlayerPuppet puppet = remote.GetComponent<PlayerPuppet>();
		if (puppet == null)
		{
			return (remote.transform.position, Vector2.zero);
		}
		return (puppet.TargetPosition, puppet.SmoothedVelocity);
	}

	public static void ResetRemoteForRoom(uint roomEpoch, Vector3 position)
	{
		_hasLastSent = false;
		foreach (PlayerFarming remote in Slots.RemotePlayers())
		{
			PlayerPuppet puppet = remote.GetComponent<PlayerPuppet>() ?? PlayerPuppet.Attach(remote);
			puppet.ResetForRoom(roomEpoch, position);
		}
	}

	public static void FlushBufferedSnapshot()
	{
		for (byte slot = 0; slot < Buffered.Length; slot++)
		{
			if (!Buffered[slot].HasValue) continue;
			var entry = Buffered[slot].Value;
			if (entry.sample.RoomEpoch > MpSession.RoomEpoch) continue;
			Buffered[slot] = null;
			if (entry.sample.RoomEpoch == MpSession.RoomEpoch)
				ApplySnapshotToRemote(entry.sample, entry.weapon, entry.weaponLevel, entry.curse,
					entry.curseLevel, entry.invincible, entry.untouchable, entry.ammo, slot);
		}
	}

	private static IEnumerator ReportLocalPlayer()
	{
		yield return new WaitForSecondsRealtime(3f);
		PlayerFarming local = Slots.Local;
		if (local == null)
		{
			MpLog.Warn($"3s after puppeting there is no local player in {PlayerFarming.Location}; players count {PlayerFarming.playersCount}");
			yield break;
		}
		Slots.PruneRemoteCameraTargets();
		string text = ((local.state != null) ? local.state.CURRENT_STATE.ToString() : "no state machine");
		string text2 = ((local.rewiredPlayer != null) ? $"rewired {local.rewiredPlayer.id}" : "no rewired player");
		string text3 = ((local.health != null) ? string.Format("{0} hp, health {1}", local.health.CurrentHP, local.health.enabled ? "on" : "off") : "no health");
		string text4 = ((CanvasConstants.instance != null) ? "canvas present" : "no canvas");
		MpLog.Info($"3s after puppeting in {PlayerFarming.Location}: local is slot {Slots.LocalIndex} " + "(" + (local.isLamb ? "lamb" : "goat") + "), " + text + ", " + text2 + ", " + text3 + ", " + text4 + ", " + string.Format("coop {0}, players count {1}, ", CoopManager.CoopActive ? "on" : "off", PlayerFarming.playersCount) + "main player " + ((PlayerFarming.Instance == local) ? "local" : (Slots.IsRemote(PlayerFarming.Instance) ? "other player's" : "none")) + ", " + $"silhouette overrides local {Diagnostics.Overrides(local)} other {Diagnostics.Overrides(Slots.Remote)}");
	}

	private static void Tick()
	{
		if (!MpSession.Connected)
		{
			return;
		}
		// Vanilla rebuilds only two actors when changing scenes, even on the host.
		if (Time.unscaledTime >= _nextPartyCheck && !MMTransition.IsPlaying &&
			!SceneSync.HasPending && !DungeonSync.InPlacePlayer && !BaseRoomSync.Placing &&
			Slots.InPlayableScene && PlayerFarming.playersCount >= 2)
		{
			_nextPartyCheck = Time.unscaledTime + 0.5f;
			int members = PartyArrival.Members();
			PlayerFarming main = Slots.Local;
			if (main != null && main.state != null && !main.GoToAndStopping &&
				main.state.CURRENT_STATE != StateMachine.State.InActive && !LetterBox.IsPlaying && !MMConversation.isPlaying)
			{
				for (int slot = 1; slot < PartySlots.MaxSupportedPlayers; slot++)
				{
					if ((members & (1 << slot)) == 0 || Slots.ForSlot(slot) != null) continue;
					_nextPartyCheck = Time.unscaledTime + 2f;
					Slots.EnsureRemoteSlot();
					break;
				}
			}
		}
		// With 2-4 players the "remote" side is a set of puppets, not one character.
		List<PlayerFarming> remotes = Slots.RemotePlayers(TickRemotes);
		for (int r = 0; r < remotes.Count && r < _puppetOwners.Length; r++)
		{
			PlayerFarming remote = remotes[r];
			if (remote == _puppetOwners[r])
			{
				continue;
			}
			if (_puppetOwners[r] != null)
			{
				PlayerPuppet.Detach(_puppetOwners[r]);
			}
			_puppetOwners[r] = remote;
			PlayerPuppet.Attach(remote);
			MpLog.Info($"puppeting remote slot {Slots.SlotOf(remote)}");
			if (NetRunner.Instance != null)
			{
				NetRunner.Instance.StartCoroutine(ReportLocalPlayer());
			}
		}
		for (int r = remotes.Count; r < PartySlots.MaxSupportedPlayers - 1; r++)
		{
			if (_puppetOwners[r] != null)
			{
				PlayerPuppet.Detach(_puppetOwners[r]);
				_puppetOwners[r] = null;
			}
		}
		PlayerFarming firstRemote = remotes.Count > 0 ? remotes[0] : null;
		if (firstRemote != _puppetOwner)
		{
			_puppetOwner = firstRemote;
			_restoreLocalAfterJoin = MpSession.IsClient && firstRemote != null;
		}
		PlayerFarming local = Slots.Local;
		if (local != null)
		{
			// The initial save handoff can create Lamb first without ever calling ResetMainPlayer.
			// Wait for vanilla placement to finish, then give control back exactly once.
			if (_restoreLocalAfterJoin && !MMTransition.IsPlaying && !DungeonSync.InPlacePlayer &&
				!BaseRoomSync.InPositionPlayer && !RitualSync.Active && RoutineReplay.Active == null)
			{
				_restoreLocalAfterJoin = false;
				PlayerFarming.Instance = local;
				Slots.PruneRemoteCameraTargets();
			}
			WatchForOrphanedAction(local);
		}
		if (local == null || Time.unscaledTime < _nextSnapshot)
		{
			return;
		}
		// Never broadcast mid-transition / mid-PlacePlayer positions (prevents stale previous-room leaks).
		if (SceneSync.HasPending || BaseRoomSync.Placing || MMTransition.IsPlaying || DungeonSync.InPlacePlayer || BaseRoomSync.InPositionPlayer || DungeonSync.IsGuestTransitioning || DungeonSync.IsHostTransitioning)
		{
			return;
		}
		PartyArrival.Tick(local);
		// Preserve the fractional period at frame rates close to 60 Hz. Starting a
		// fresh period every frame used to halve the rate on a slightly early frame.
		_nextSnapshot = Mathf.Max(_nextSnapshot + SnapshotInterval, Time.unscaledTime + SnapshotInterval * 0.5f);
		VisualSync.ShareLocalTrack(local);
		StateMachine state = local.state;
		if (state == null)
		{
			return;
		}

		double senderTime = Time.realtimeSinceStartup;
		Vector3 position = local.transform.position;
		Vector2 velocity = ComputeLocalVelocity(local, position, senderTime);
		_lastSentPos = position;
		_lastSentTime = senderTime;
		_hasLastSent = true;

		uint seq = ++_sendSeq;
		uint roomEpoch = MpSession.RoomEpoch;
		float facing = state.facingAngle;
		float look = state.LookAngle;
		byte state2 = (byte)state.CURRENT_STATE;
		int weapon = (int)local.currentWeapon;
		int weaponLevel = local.currentWeaponLevel;
		int curse = (int)local.currentCurse;
		int curseLevel = local.currentCurseLevel;
		bool invincible = local.health != null && local.health.invincible;
		bool untouchable = local.health != null && local.health.untouchable;
		float ammo = AmmoOf(local);
		byte senderSlot = (byte)(MpSession.IsClient ? MpSession.LocalSlot : 0);

		MpSession.Send(MsgId.PlayerSnapshot, (NetWriter w) =>
		{
			w.WriteUInt(seq);
			w.WriteUInt(roomEpoch);
			w.WriteByte(senderSlot);
			w.WriteDouble(senderTime);
			w.WriteVector3(position);
			w.WriteVector2(velocity);
			w.WriteFloat(facing);
			w.WriteFloat(look);
			w.WriteByte(state2);
			w.WriteInt(weapon);
			w.WriteInt(weaponLevel);
			w.WriteInt(curse);
			w.WriteInt(curseLevel);
			w.WriteBool(invincible);
			w.WriteBool(untouchable);
			w.WriteFloat(ammo);
		}, reliable: false);
	}

	private static Vector2 ComputeLocalVelocity(PlayerFarming local, Vector3 pos, double now)
	{
		Vector2 vel = Vector2.zero;
		if (_hasLastSent)
		{
			double dt = now - _lastSentTime;
			// Match SnapshotSmoother.minSampleDt and _nextSnapshot's half-interval floor so
			// slightly early high-FPS frames never zero out predictive velocity.
			if (dt >= 0.008 && dt <= 0.5)
			{
				vel = new Vector2((float)((pos.x - _lastSentPos.x) / dt), (float)((pos.y - _lastSentPos.y) / dt));
			}
		}
		else if (local.unitObject != null)
		{
			vel = new Vector2(local.unitObject.vx, local.unitObject.vy);
		}
		float magSq = vel.sqrMagnitude;
		if (magSq > 324f) // 18 u/s cap
		{
			vel = Vector2.zero; // A teleport or a timing spike is not predictive motion.
		}
		return vel;
	}

	private static void WatchForOrphanedAction(PlayerFarming local)
	{
		StateMachine state = local.state;
		Interaction interaction = ((local.interactor != null) ? local.interactor.CurrentInteraction : null);
		if (interaction != null)
		{
			_driver = interaction;
		}
		if (state == null || state.CURRENT_STATE != StateMachine.State.CustomAnimation)
		{
			if (interaction == null)
			{
				_driver = null;
			}
			_actionSince = -1f;
			return;
		}
		string text = ((local.Spine != null && local.Spine.AnimationState != null) ? local.Spine.AnimationState.GetCurrent(0) : null)?.Animation?.Name;
		if (_driver != null || text == null || !text.StartsWith("actions/"))
		{
			_actionSince = -1f;
		}
		else if (_actionSince < 0f)
		{
			_actionSince = Time.unscaledTime;
		}
		else if (!(Time.unscaledTime - _actionSince < OrphanSeconds))
		{
			_actionSince = -1f;
			_driver = null;
			state.CURRENT_STATE = StateMachine.State.Idle;
			Diagnostics.Count("action-freed");
			MpLog.Info("'" + text + "' was left running with nothing driving it, most likely because " + MpSession.PeerName + " removed what you were working on; freed you");
		}
	}

	private static float AmmoOf(PlayerFarming player)
	{
		FaithAmmo faithAmmo = ((player.hudHearts != null) ? player.hudHearts.faithAmmo : null);
		if (!(faithAmmo != null))
		{
			return -1f;
		}
		return faithAmmo.Ammo;
	}

	private static void OnSnapshot(RemotePeer peer, NetReader reader, byte? relayed = null)
	{
		uint seq = reader.ReadUInt();
		uint roomEpoch = reader.ReadUInt();
		byte senderSlot = relayed ?? reader.ReadByte();
		if (senderSlot >= Buffered.Length || senderSlot == MpSession.LocalSlot ||
			(MpSession.IsHost && senderSlot != peer.Slot) ||
			(MpSession.IsClient && (relayed.HasValue ? senderSlot == 0 : senderSlot != 0))) return;
		double senderTime = reader.ReadDouble();
		Vector3 position = reader.ReadVector3();
		Vector2 velocity = reader.ReadVector2();
		float facing = reader.ReadFloat();
		float look = reader.ReadFloat();
		byte stateByte = reader.ReadByte();
		EquipmentType weapon = (EquipmentType)reader.ReadInt();
		int weaponLevel = reader.ReadInt();
		EquipmentType curse = (EquipmentType)reader.ReadInt();
		int curseLevel = reader.ReadInt();
		bool invincible = reader.ReadBool();
		bool untouchable = reader.ReadBool();
		float ammo = reader.ReadFloat();


		var sample = new SnapshotSample(
			seq,
			roomEpoch,
			senderTime,
			new NetVec3(position.x, position.y, position.z),
			new NetVec2(velocity.x, velocity.y),
			facing,
			look,
			stateByte,
			hasExplicitVelocity: true);

		if (SceneSync.HasPending || BaseRoomSync.Placing) return;
		if (MpSession.IsClient && (DungeonSync.IsGuestTransitioning || MMTransition.IsPlaying))
		{
			var prior = Buffered[senderSlot];
			if (DungeonSync.ShouldBufferSnapshot(roomEpoch) &&
				(!prior.HasValue || prior.Value.sample.RoomEpoch != roomEpoch || SnapshotSmoother.IsNewerSeq(seq, prior.Value.sample.Seq)))
			{
				Buffered[senderSlot] = (sample, weapon, weaponLevel, curse, curseLevel, invincible, untouchable, ammo);
			}
			return;
		}

		if (!SyncMutants.DisableSnapshotSeqAndEpoch && roomEpoch != 0u && roomEpoch != MpSession.RoomEpoch)
		{
			return;
		}

		// Host fans a guest's snapshot out to the other guests so 3-4 players all see each other.
		if (MpSession.IsHost && senderSlot != 0)
		{
			RelaySnapshot(peer, senderSlot, w =>
			{
				w.WriteUInt(seq);
				w.WriteUInt(roomEpoch);
				w.WriteDouble(senderTime);
				w.WriteVector3(position);
				w.WriteVector2(velocity);
				w.WriteFloat(facing);
				w.WriteFloat(look);
				w.WriteByte(stateByte);
				w.WriteInt((int)weapon);
				w.WriteInt(weaponLevel);
				w.WriteInt((int)curse);
				w.WriteInt(curseLevel);
				w.WriteBool(invincible);
				w.WriteBool(untouchable);
				w.WriteFloat(ammo);
			});
		}

		ApplySnapshotToRemote(sample, weapon, weaponLevel, curse, curseLevel, invincible, untouchable, ammo, senderSlot);
	}

	private static void OnAnimationRelayed(NetReader reader)
	{
		if (MpSession.IsClient) OnAnimation(null, reader, relayed: true);
	}

	// Host relays a guest's snapshot to the other guests under the guest's slot.
	private static void RelaySnapshot(RemotePeer from, byte senderSlot, Action<NetWriter> body)
	{
		if (!MpSession.IsHost || !MpSession.Connected || from == null)
		{
			return;
		}
		MpSession.SendExcept(from, MsgId.PlayerSnapshotRelayed, (NetWriter w) =>
		{
			w.WriteByte(senderSlot);
			body(w);
		}, reliable: false);
	}

	private static void OnSnapshotRelayed(NetReader reader)
	{
		if (MpSession.IsClient) OnSnapshot(null, reader, reader.ReadByte());
	}

	private static PlayerFarming ResolveRemoteCharacter(byte netSlot)
	{
		PlayerFarming candidate = Slots.ForSlot(netSlot);
		return Slots.IsRemote(candidate) ? candidate : null;
	}

	private static void ApplySnapshotToRemote(
		SnapshotSample sample,
		EquipmentType weapon,
		int weaponLevel,
		EquipmentType curse,
		int curseLevel,
		bool invincible,
		bool untouchable,
		float ammo,
		byte senderSlot)
	{
		PlayerFarming remote = ResolveRemoteCharacter(senderSlot);
		if (remote == null)
		{
			return;
		}
		PlayerPuppet puppet = remote.GetComponent<PlayerPuppet>() ?? PlayerPuppet.Attach(remote);
		// Vanilla host doors can complete without calling the guest placement callback.
		// Only the current session epoch may reset the smoother.
		if (puppet.ActiveEpoch != sample.RoomEpoch && sample.RoomEpoch == MpSession.RoomEpoch)
		{
			puppet.ResetForRoom(sample.RoomEpoch, remote.transform.position);
		}
		int ping = MpSession.NetPingMs;
		if (MpSession.IsHost)
		{
			foreach (var peer in MpSession.Peers)
				if (peer.Slot == senderSlot)
				{
					ping = peer.SteamPingMs >= 0 ? peer.SteamPingMs : peer.RoundTripMs;
					break;
				}
		}
		if (!puppet.Apply(sample, ping))
		{
			return;
		}
		PartyArrival.Observe(sample.RoomEpoch, senderSlot, sample.State);
		ApplyEquipment(remote, weapon, weaponLevel, curse, curseLevel);
		ApplyAmmo(remote, ammo);
		if (MpSession.IsHost && remote.health != null && !remote.IsKnockedOut)
		{
			bool flag2 = remote.playerController != null && remote.playerController.invincibleTimer > 0f;
			remote.health.invincible = invincible | flag2;
			remote.health.untouchable = untouchable;
		}
	}

	private static void ApplyEquipment(PlayerFarming remote, EquipmentType weapon, int weaponLevel, EquipmentType curse, int curseLevel)
	{
		try
		{
			if ((remote.currentWeapon != weapon || remote.currentWeaponLevel != weaponLevel) && remote.playerWeapon != null)
			{
				remote.playerWeapon.SetWeapon(weapon, weaponLevel);
			}
			if ((remote.currentCurse != curse || remote.currentCurseLevel != curseLevel) && remote.playerSpells != null)
			{
				remote.playerSpells.SetSpell(curse, curseLevel);
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("equipment sync: " + ex.Message);
		}
	}

	private static void ApplyAmmo(PlayerFarming remote, float ammo)
	{
		if (ammo < 0f)
		{
			return;
		}
		FaithAmmo faithAmmo = ((remote.hudHearts != null) ? remote.hudHearts.faithAmmo : null);
		if (faithAmmo == null || Mathf.Abs(faithAmmo.Ammo - ammo) < 0.5f)
		{
			return;
		}
		try
		{
			faithAmmo.Ammo = ammo;
		}
		catch (Exception ex)
		{
			MpLog.Warn("ammo sync: " + ex.Message);
		}
	}

	public static void SendAnimation(string animation, bool loop)
	{
		if (MpSession.Connected)
		{
			byte senderSlot = (byte)(MpSession.IsClient ? MpSession.LocalSlot : 0);
			MpSession.Send(MsgId.PlayerAnimation, (NetWriter w) =>
			{
				w.WriteByte(senderSlot);
				w.WriteUInt(MpSession.RoomEpoch);
				w.WriteUInt(_sendSeq);
				w.WriteString(animation);
				w.WriteBool(loop);
			}, reliable: true);
		}
	}

	private static void OnAnimation(RemotePeer peer, NetReader reader, bool relayed = false)
	{
		byte slot = reader.ReadByte();
		uint epoch = reader.ReadUInt();
		uint seq = reader.ReadUInt();
		if (epoch != MpSession.RoomEpoch || SceneSync.HasPending || slot == MpSession.LocalSlot ||
			(MpSession.IsHost && peer.Slot != slot) || (MpSession.IsClient && relayed != (slot != 0))) return;
		string animation = reader.ReadString();
		bool loop = reader.ReadBool();
		if (MpSession.IsHost)
		{
			MpSession.SendExcept(peer, MsgId.PlayerAnimationRelayed, w =>
			{
				w.WriteByte(slot);
				w.WriteUInt(epoch);
				w.WriteUInt(seq);
				w.WriteString(animation);
				w.WriteBool(loop);
			}, reliable: true);
		}
		PlayerFarming remote = ResolveRemoteCharacter(slot);
		if (remote == null) return;
		PlayerPuppet puppet = remote.GetComponent<PlayerPuppet>() ?? PlayerPuppet.Attach(remote);
		if (!puppet.BeginAnimation(seq)) return;
		StateMachine state = remote.state;
		Replaying = true;
		try
		{
			if (state != null) state.LockStateChanges = false;
			remote.CustomAnimation(animation, loop);
			VisualSync.PlayEmoteSound(remote, animation);
		}
		finally
		{
			if (state != null) state.LockStateChanges = true;
			Replaying = false;
		}
	}

	public static void PeerGoToAndStop(PlayerFarming player, Vector3 target, GameObject lookTo, bool idleOnEnd, bool disableCollider, float maxDuration, bool forcePositionOnTimeout)
	{
		if (Replaying || !MpSession.IsHost || !MpSession.Connected || player == null || !Slots.IsRemote(player))
		{
			return;
		}
		_sentWalkEpoch = null;
		if (FollowerCommandSync.Replaying || (lookTo != null && lookTo.GetComponentInParent<Follower>() != null && !RitualSync.Active))
		{
			return;
		}
		// Never relay room-entry, transition, altar-walk, ritual-replay, or disabled-conversation walk orders.
		if (DungeonSync.InPlacePlayer || BaseRoomSync.InPositionPlayer || BaseRoomSync.Replaying || MMTransition.IsPlaying || DungeonSync.IsHostInDoorImmunity() || RitualSync.ReplayActive || RitualSync.InAltarWalk)
		{
			return;
		}
		if (!Features.On(Feature.Conversations) && (MMTools.MMConversation.isPlaying || LetterBox.IsPlaying))
		{
			return;
		}
		Diagnostics.Count("walk-sent");
		uint roomEpoch = MpSession.RoomEpoch;
		_sentWalkEpoch = roomEpoch;
		bool hasLook = lookTo != null;
		Vector3 look = (hasLook ? lookTo.transform.position : Vector3.zero);
		float safeDuration = (maxDuration <= 0f || maxDuration > MaxWalkOrderSeconds) ? MaxWalkOrderSeconds : maxDuration;
		MpSession.Send(MsgId.PlayerGoTo, (NetWriter w) =>
		{
			w.WriteUInt(roomEpoch);
			w.WriteByte(0);
			w.WriteVector3(target);
			w.WriteBool(hasLook);
			w.WriteVector3(look);
			w.WriteBool(idleOnEnd);
			w.WriteBool(disableCollider);
			w.WriteFloat(safeDuration);
			w.WriteBool(forcePositionOnTimeout);
		}, reliable: true);
	}

	public static void PeerEndGoToAndStop(PlayerFarming player)
	{
		if (Replaying || !MpSession.IsHost || !MpSession.Connected || player == null || !Slots.IsRemote(player))
		{
			return;
		}
		// A replayed command can end its walk asynchronously. Only forward ends
		// for a walk we actually started on the guest in this room.
		if (_sentWalkEpoch != MpSession.RoomEpoch)
			return;
		_sentWalkEpoch = null;
		if (FollowerCommandSync.Replaying || DungeonSync.InPlacePlayer || BaseRoomSync.InPositionPlayer || MMTransition.IsPlaying)
		{
			return;
		}
		uint roomEpoch = MpSession.RoomEpoch;
		MpSession.Send(MsgId.PlayerGoTo, (NetWriter w) =>
		{
			w.WriteUInt(roomEpoch);
			w.WriteByte(1);
			w.WriteVector3(Vector3.zero);
			w.WriteBool(value: false);
			w.WriteVector3(Vector3.zero);
			w.WriteBool(value: false);
			w.WriteBool(value: false);
			w.WriteFloat(0f);
			w.WriteBool(value: false);
		}, reliable: true);
	}

	private static void OnGoTo(NetReader reader)
	{
		uint roomEpoch = reader.ReadUInt();
		byte b = reader.ReadByte();
		Vector3 targetPosition = reader.ReadVector3();
		bool flag = reader.ReadBool();
		Vector3 position = reader.ReadVector3();
		bool idleOnEnd = reader.ReadBool();
		bool disableCollider = reader.ReadBool();
		float num = reader.ReadFloat();
		bool forcePositionOnTimeout = reader.ReadBool();
		if (!MpSession.IsClient)
		{
			return;
		}
		// Drop stale-epoch or mid-transition walk orders completely.
		if (!SyncMutants.DisableRoomTransitionEpoch)
		{
			if (roomEpoch != MpSession.RoomEpoch || DungeonSync.IsGuestTransitioning || MMTransition.IsPlaying)
			{
				return;
			}
		}
		PlayerFarming local = Slots.Local;
		if (local == null)
		{
			return;
		}
		uint generation = ++_walkGeneration;
		if (FollowerCommandSync.HasActiveLocalInteraction && !RitualSync.Active)
			return;
		Diagnostics.Count("walk-shown");
		Replaying = true;
		try
		{
			if (b == 1)
			{
				if (local.GoToAndStopping)
				{
					local.EndGoToAndStop();
				}
				return;
			}
			targetPosition = Slots.ClampToWalkableBounds(targetPosition, out bool clamped);
			if (clamped)
			{
				disableCollider = false;
			}
			GameObject lookToObject = null;
			if (flag)
			{
				if (_lookAnchor == null)
				{
					_lookAnchor = new GameObject("MP GoTo Anchor");
				}
				_lookAnchor.transform.position = position;
				lookToObject = _lookAnchor;
			}
			float safeDuration = (num <= 0f || num > MaxWalkOrderSeconds) ? MaxWalkOrderSeconds : num;
			// Never let a walk order leave Guest stranded InActive when no dialogue/cutscene/ritual is active on Guest!
			if (!idleOnEnd && !MMTools.MMConversation.isPlaying && !LetterBox.IsPlaying && !RitualSync.Active && RoutineReplay.Active == null)
			{
				idleOnEnd = true;
			}
			local.GoToAndStop(targetPosition, lookToObject, idleOnEnd, disableCollider, null, safeDuration, forcePositionOnTimeout: false);
			if (NetRunner.Instance != null)
			{
				NetRunner.Instance.StartCoroutine(ReleaseWalk(local, safeDuration, roomEpoch, generation));
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("following the host's walk order: " + ex.Message);
		}
		finally
		{
			Replaying = false;
		}
	}

	private static IEnumerator ReleaseWalk(PlayerFarming player, float seconds, uint epoch, uint generation)
	{
		yield return new WaitForSecondsRealtime(Mathf.Min(seconds, MaxWalkOrderSeconds) + 0.5f);
		if (player == null || !player.GoToAndStopping || epoch != MpSession.RoomEpoch ||
			generation != _walkGeneration || FollowerCommandSync.HasActiveLocalInteraction)
		{
			yield break;
		}
		Replaying = true;
		try
		{
			player.EndGoToAndStop();
			PlayerFarming.SetCollidersActive(collidersActive: true);
			if (player.state != null && (player.state.CURRENT_STATE == StateMachine.State.InActive || player.state.CURRENT_STATE == StateMachine.State.Moving))
			{
				player.state.CURRENT_STATE = StateMachine.State.Idle;
			}
			Vector3 safe = Slots.ClampToWalkableBounds(player.transform.position, out bool clamped);
			if (clamped)
			{
				player.transform.position = safe;
				if (player.unitObject != null && player.unitObject.rb != null)
				{
					player.unitObject.rb.position = safe;
				}
			}
			MpLog.Info("the walk order from the host timed out; restored control safely");
		}
		finally
		{
			Replaying = false;
		}
	}

	private static void Release()
	{
		_nextPartyCheck = 0f;
		TickRemotes.Clear();
		for (int i = 0; i < _puppetOwners.Length; i++)
		{
			if (_puppetOwners[i] != null) PlayerPuppet.Detach(_puppetOwners[i]);
			_puppetOwners[i] = null;
		}
		_puppetOwner = null;
		_restoreLocalAfterJoin = false;
		_driver = null;
		_sentWalkEpoch = null;
		_walkGeneration++;
		_actionSince = -1f;
		_sendSeq = 0u;
		_hasLastSent = false;
		Array.Clear(Buffered, 0, Buffered.Length);
	}
}
