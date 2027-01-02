using System;
using System.Collections;
using System.Collections.Generic;
using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Patches;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.UI;
using Lamb.UI;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class BaseRoomSync
{
	private const float MatchRadius = 6f;

	internal static bool Replaying;
	internal static bool InPositionPlayer;

	private static float _nextNotice;
	private static float _nextGuestRequest;
	private static float _doorImmuneUntil;

	private static bool _hasPendingBaseRoom;
	private static uint _pendingEpoch;
	private static FollowerLocation _pendingDest;
	private static Vector3 _pendingDoorPos;
	private static float _pendingQueuedAt;
	private static int _placementGeneration;
	private static uint _placingEpoch;

	internal static bool Placing => _placingEpoch != 0;

	public static bool IsDoorImmune => PartyArrival.Waiting || (!SyncMutants.DisableRoomTransitionEpoch && Time.unscaledTime < _doorImmuneUntil);

	internal static void ClearPending()
	{
		_placementGeneration++;
		_placingEpoch = 0;
		_hasPendingBaseRoom = false;
	}

	private static bool IsBaseSubLocation(FollowerLocation loc)
	{
		return loc == FollowerLocation.Base || loc == FollowerLocation.Church || loc == FollowerLocation.DoorRoom || loc == FollowerLocation.DLC_ShrineRoom;
	}

	public static void Register()
	{
		MpSession.Register(MsgId.BaseRoom, OnBaseRoom);
		MpSession.Register(MsgId.BaseRoomRequest, OnBaseRoomRequest);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			Replaying = false;
			InPositionPlayer = false;
			_doorImmuneUntil = _nextNotice = _nextGuestRequest = 0f;
			ClearPending();
		};
	}

	private static void Tick()
	{
		if (!_hasPendingBaseRoom || !MpSession.IsClient || !MpSession.Connected || Placing)
		{
			return;
		}
		if (Time.unscaledTime - _pendingQueuedAt > 12f)
		{
			MpLog.Warn($"pending base door to {_pendingDest} (epoch {_pendingEpoch}) timed out");
			_hasPendingBaseRoom = false;
			return;
		}
		if (SaveHandoff.Receiving || SceneSync.HasPending || MMTransition.IsPlaying || Slots.Local == null || Slots.Local.state == null)
		{
			return;
		}
		if (IsBaseSubLocation(_pendingDest) && BiomeBaseManager.Instance == null)
		{
			return;
		}
		FollowerLocation dest = _pendingDest;
		Vector3 doorPos = _pendingDoorPos;
		uint epoch = _pendingEpoch;
		_hasPendingBaseRoom = false;
		if (epoch <= MpSession.RoomEpoch) return;
		if (PlayerFarming.Location == dest)
		{
			MpSession.SetRoomEpoch(epoch);
			PlayerSync.ResetRemoteForRoom(epoch, Slots.Local.transform.position);
			return;
		}
		MpLog.Info($"flushing buffered base door to {dest} (epoch {epoch})");
		ExecuteLocalTransition(dest, doorPos, epoch, isHostInitiated: false);
	}

	public static bool BeforeTrigger(EnterBuilding door, Collider2D collider)
	{
		if (!MpSession.Connected || Replaying || door == null || collider == null)
		{
			return true;
		}
		PlayerFarming component = collider.GetComponent<PlayerFarming>();
		if (component == null)
		{
			return true;
		}
		if (Slots.IsRemote(component))
		{
			MpLog.Info($"ignored the door to {door.Destination} hit by the remote player's puppet");
			return false;
		}
		if (IsDoorImmune || MMTransition.IsPlaying)
		{
			return false;
		}
		if (!MpSession.IsClient || component != Slots.Local)
		{
			return true;
		}
		MenuPatches.PruneStaleMenus(clearForceBlock: false);
		if (UIMenuBase.ActiveMenus.Count > 0 || RitualSync.Active)
		{
			return false;
		}

		bool allowTrigger = Plugin.GuestCanTriggerDoors == null || Plugin.GuestCanTriggerDoors.Value;
		if (allowTrigger)
		{
			if (Time.unscaledTime >= _nextGuestRequest)
			{
				_nextGuestRequest = Time.unscaledTime + 1f;
				SendGuestBaseRoomRequest(door.Destination, door.transform.position, pingOnly: false);
			}
			return false;
		}

		if (Time.unscaledTime >= _nextNotice)
		{
			_nextNotice = Time.unscaledTime + 3f;
			SendGuestBaseRoomRequest(door.Destination, door.transform.position, pingOnly: true);
			MpSession.Say($"asked {MpSession.PeerName} to enter {door.Destination}");
		}
		return false;
	}

	private static void SendGuestBaseRoomRequest(FollowerLocation destination, Vector3 doorPos, bool pingOnly)
	{
		uint epoch = MpSession.RoomEpoch;
		int dest = (int)destination;
		MpSession.Send(MsgId.BaseRoomRequest, (NetWriter w) =>
		{
			w.WriteUInt(epoch);
			w.WriteInt(dest);
			w.WriteVector3(doorPos);
			w.WriteBool(pingOnly);
		}, reliable: true);
	}

	public static void HostTriggered(EnterBuilding door, Collider2D collider, bool wasTriggered)
	{
		if (!MpSession.IsHost || !MpSession.Connected || Replaying || door == null || collider == null || wasTriggered || !door._triggered)
		{
			return;
		}
		PlayerFarming component = collider.GetComponent<PlayerFarming>();
		if (component == null || component != Slots.Local)
		{
			return;
		}
		BroadcastHostBaseRoom(door.Destination, door.transform.position);
	}

	private static void BroadcastHostBaseRoom(FollowerLocation destination, Vector3 doorPos)
	{
		uint epoch = MpSession.AdvanceRoomEpoch();
		_doorImmuneUntil = Time.unscaledTime + (float)RoomTransitionStateMachine.DefaultDoorImmunitySeconds;
		Vector3 hostPos = Slots.Local != null ? Slots.Local.transform.position : doorPos;
		int dest = (int)destination;
		MpSession.Send(MsgId.BaseRoom, (NetWriter w) =>
		{
			w.WriteUInt(epoch);
			w.WriteInt(dest);
			w.WriteVector3(doorPos);
			w.WriteVector3(hostPos);
		}, reliable: true);

		FlightRecorder.RecordEvent("base_door_sent", new Dictionary<string, object>
		{
			["epoch"] = epoch,
			["dest"] = destination.ToString()
		});
		MpLog.Info($"host went through the door to {destination} (epoch {epoch})");
	}

	private static void OnBaseRoomRequest(NetReader reader)
	{
		uint clientEpoch = reader.ReadUInt();
		FollowerLocation destination = (FollowerLocation)reader.ReadInt();
		Vector3 doorPos = reader.ReadVector3();
		bool pingOnly = reader.ReadBool();

		if (!MpSession.IsHost || !MpSession.Connected || clientEpoch != MpSession.RoomEpoch)
		{
			return;
		}
		if (pingOnly || (Plugin.GuestCanTriggerDoors != null && !Plugin.GuestCanTriggerDoors.Value))
		{
			Toasts.Show(Tone.Info, "!", $"{MpSession.PeerName} wants to enter {destination}");
			MpLog.Info($"{MpSession.PeerName} pinged the door to {destination}");
			return;
		}
		MenuPatches.PruneStaleMenus(clearForceBlock: false);
		if (MMTransition.IsPlaying || IsDoorImmune || UIMenuBase.ActiveMenus.Count > 0 || RitualSync.Active || ChoiceMenuSync.PeerChoosing)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		if (PlayerFarming.Location == destination || local == null || local.state == null ||
			local.state.CURRENT_STATE == StateMachine.State.InActive || local.GoToAndStopping ||
			(MMConversation.isPlaying && !MMConversation.isBark) || LetterBox.IsPlaying ||
			PlayerFarming.IsAnyPlayerCarryingBody() || PlayerFarming.IsAnyPlayerChargingSnowball() ||
			PlayerFarming.IsAnyPlayerInInteractionWithRanchable())
		{
			return;
		}

		MpLog.Info($"{MpSession.PeerName} requested base transition to {destination}; executing on host");
		ExecuteLocalTransition(destination, doorPos, MpSession.RoomEpoch + 1u, isHostInitiated: true);
	}

	private static void OnBaseRoom(NetReader reader)
	{
		uint epoch = reader.ReadUInt();
		FollowerLocation destination = (FollowerLocation)reader.ReadInt();
		Vector3 doorPos = reader.ReadVector3();
		Vector3 hostSpawn = reader.ReadVector3();
		_ = hostSpawn;

		if (!MpSession.IsClient)
		{
			return;
		}

		if (!SyncMutants.DisableRoomTransitionEpoch && (epoch <= MpSession.RoomEpoch || epoch <= _placingEpoch ||
			(_hasPendingBaseRoom && epoch <= _pendingEpoch)))
		{
			return;
		}

		FlightRecorder.RecordEvent("base_door_recv", new Dictionary<string, object>
		{
			["epoch"] = epoch,
			["dest"] = destination.ToString()
		});
		_hasPendingBaseRoom = true;
		_pendingEpoch = epoch;
		_pendingDest = destination;
		_pendingDoorPos = doorPos;
		_pendingQueuedAt = Time.unscaledTime;
		Tick();
	}

	private static void ExecuteLocalTransition(FollowerLocation destination, Vector3 doorPos, uint targetEpoch, bool isHostInitiated)
	{
		EnterBuilding[] allDoors = UnityEngine.Object.FindObjectsOfType<EnterBuilding>(includeInactive: true);
		var candidates = new List<DoorCandidate>(allDoors.Length);
		for (int i = 0; i < allDoors.Length; i++)
		{
			EnterBuilding eb = allDoors[i];
			if (eb != null)
			{
				Vector3 p = eb.transform.position;
				candidates.Add(new DoorCandidate((int)eb.Destination, new NetVec3(p.x, p.y, p.z), eb.isActiveAndEnabled, i));
			}
		}

		bool allowFallback = CanUseBiomeBaseManagerFallback(destination);
		DoorMatchResult match = RoomTransitionStateMachine.ResolveBaseDoor(
			(int)destination,
			new NetVec3(doorPos.x, doorPos.y, doorPos.z),
			candidates,
			MatchRadius,
			allowFallback);

		if (!match.Found)
		{
			MpLog.Warn($"no door to {destination} near {doorPos} and no BiomeBaseManager fallback available");
			return;
		}

		PlayerFarming local = Slots.Local;
		Collider2D collider2D = ((local != null) ? local.GetComponent<Collider2D>() : null);
		if (local == null || local.state == null)
		{
			return;
		}

		if (isHostInitiated && (match.MatchedIndex < 0 || !allDoors[match.MatchedIndex].isActiveAndEnabled ||
			allDoors[match.MatchedIndex]._triggered || match.Mode != DoorMatchMode.ExactRadius))
			return;

		if (isHostInitiated)
		{
			BroadcastHostBaseRoom(destination, doorPos);
			targetEpoch = MpSession.RoomEpoch;
		}

		int generation = ++_placementGeneration;
		_placingEpoch = targetEpoch;
		NetRunner.Instance.StartCoroutine(WatchPlacement(generation));
		Replaying = true;
		try
		{
			foreach (PlayerFarming player in PlayerFarming.players)
			{
				if (player != null && player.GoToAndStopping)
				{
					player.AbortGoTo();
				}
			}
			PlayerFarming.Instance?.DropDeadFollower();
			PlayerFarming.SetStateForAllPlayers(StateMachine.State.InActive);
			FollowerLocation from = PlayerFarming.Location;
			Vector3 wasAt = local.transform.position;

			if (match.Mode == DoorMatchMode.BiomeBaseManagerFallback)
			{
				MpLog.Info($"following to {destination} via BiomeBaseManager direct fallback (no local EnterBuilding present)");
				MMTransition.Play(MMTransition.TransitionType.ChangeRoom, MMTransition.Effect.BlackFade, MMTransition.NO_SCENE, 0.4f, "", () =>
				{
					if (generation != _placementGeneration) return;
					if (destination == FollowerLocation.Church)
					{
						TempleDecorationsManager.Instance?.SpawnDecorations(null, forceReload: false);
					}
					else if (destination == FollowerLocation.Base)
					{
						TempleDecorationsManager.Instance?.UnloadDecorations();
					}
					RunBiomeBaseFallback(destination, from, wasAt, local, targetEpoch);
				});
				return;
			}

			EnterBuilding door = allDoors[match.MatchedIndex];
			door.playerFarming = local;
			door.placedPlayer = false;
			if (match.Mode == DoorMatchMode.DestinationFallback)
			{
				MpLog.Info($"matched {destination} door via destination fallback ({match.Distance:0.1}u from host door)");
			}

			MMTransition.Play(MMTransition.TransitionType.ChangeRoom, MMTransition.Effect.BlackFade, MMTransition.NO_SCENE, 0.4f, "", () =>
			{
				if (generation != _placementGeneration || door == null) return;
				door._triggered = true;
				InPositionPlayer = true;
				try
				{
					if (destination == FollowerLocation.Church)
					{
						TempleDecorationsManager.Instance?.SpawnDecorations(null, forceReload: false);
					}
					else if (destination == FollowerLocation.Base)
					{
						TempleDecorationsManager.Instance?.UnloadDecorations();
					}
					door.DoTrigger();
				}
				finally
				{
					door._triggered = false;
					InPositionPlayer = false;
				}
				FinalizePlacement(destination, from, wasAt, local, targetEpoch, match.Mode);
			});

			if (collider2D != null)
			{
				door.Player = collider2D.gameObject;
			}
			if (door.HideCanvasConstants)
			{
				CanvasConstants.instance?.Hide();
			}
			if (door.ShowCanvasConstants)
			{
				CanvasConstants.instance?.Show();
			}
			door.lastVisitTime = Time.time;
			MpLog.Info($"following through the door to {destination} ({match.Mode})");
		}
		catch (Exception ex)
		{
			MpLog.Warn($"following through the door to {destination}: {ex.Message}");
		}
		finally
		{
			Replaying = false;
		}
	}

	private static bool CanUseBiomeBaseManagerFallback(FollowerLocation destination)
	{
		if (BiomeBaseManager.Instance == null)
		{
			return false;
		}
		return destination == FollowerLocation.Church
			|| destination == FollowerLocation.Base
			|| destination == FollowerLocation.DoorRoom
			|| destination == FollowerLocation.DLC_ShrineRoom;
	}

	private static void RunBiomeBaseFallback(FollowerLocation destination, FollowerLocation from, Vector3 wasAt, PlayerFarming local, uint targetEpoch)
	{
		InPositionPlayer = true;
		try
		{
			PlayerFarming.SetCollidersActive(collidersActive: false);
			PlayerFarming.SetStateForAllPlayers(StateMachine.State.InActive);
			for (int i = 0; i < PlayerFarming.playersCount; i++)
			{
				if (PlayerFarming.players[i] != null && PlayerFarming.players[i].GoToAndStopping)
				{
					PlayerFarming.players[i].AbortGoTo();
				}
			}

			// Activate destination room FIRST so its LocationManager is enabled and registered,
			// while PlayerFarming.Location still equals `from` (needed by ActivateRoom's ExitedBuilding check).
			BiomeBaseManager bbm = BiomeBaseManager.Instance;
			if (bbm != null)
			{
				switch (destination)
				{
				case FollowerLocation.Church:
					bbm.ActivateChurch();
					break;
				case FollowerLocation.Base:
					bbm.ActivateRoom();
					break;
				case FollowerLocation.DoorRoom:
					bbm.ActivateDoorRoom();
					break;
				case FollowerLocation.DLC_ShrineRoom:
					bbm.ActivateDLCShrineRoom();
					break;
				}
			}

			if (LocationManager.LocationManagers.TryGetValue(destination, out LocationManager lm) && lm != null)
			{
				lm.PositionPlayer(local.gameObject);
			}
			else
			{
				PlayerFarming.LastLocation = from;
				PlayerFarming.Location = destination;
			}

			PlayerFarming.SetStateForAllPlayers();
			PlayerFarming.SetCollidersActive(collidersActive: true);
		}
		catch (Exception ex)
		{
			MpLog.Warn($"BiomeBaseManager fallback to {destination}: {ex.Message}");
		}
		finally
		{
			InPositionPlayer = false;
		}

		FinalizePlacement(destination, from, wasAt, local, targetEpoch, DoorMatchMode.BiomeBaseManagerFallback);
	}

	private static IEnumerator WatchPlacement(int generation)
	{
		float deadline = Time.realtimeSinceStartup + 12f;
		while (generation == _placementGeneration && Placing && Time.realtimeSinceStartup < deadline)
			yield return null;
		if (generation == _placementGeneration && Placing)
		{
			MpLog.Warn($"base placement {_placingEpoch} did not complete");
			_placingEpoch = 0;
			_placementGeneration++;
		}
	}

	private static void FinalizePlacement(FollowerLocation destination, FollowerLocation from, Vector3 wasAt, PlayerFarming local, uint targetEpoch, DoorMatchMode mode)
	{
		NetRunner.Instance.StartCoroutine(WhenActivated(_placementGeneration));

		IEnumerator WhenActivated(int generation)
		{
			// ActivateLocationRoutine publishes the destination after WaitForEndOfFrame.
			while (generation == _placementGeneration && PlayerFarming.Location != destination)
				yield return null;
			if (local == null || generation != _placementGeneration || targetEpoch != _placingEpoch)
				yield break;
			_placingEpoch = 0;
			if (targetEpoch < MpSession.RoomEpoch) yield break;
			MpSession.SetRoomEpoch(targetEpoch);
			Place(destination, from, wasAt, local, targetEpoch, mode);
		}
	}

	private static void Place(FollowerLocation destination, FollowerLocation from, Vector3 wasAt, PlayerFarming local, uint targetEpoch, DoorMatchMode mode)
	{
		PlayerFarming.Instance = local;
		Vector3 safePos = Slots.ClampToWalkableBounds(local.transform.position, out bool clamped);
		if (clamped)
		{
			local.transform.position = safePos;
			if (local.unitObject != null && local.unitObject.rb != null)
			{
				local.unitObject.rb.position = safePos;
			}
		}

		PlayerFarming remote = Slots.Remote;
		if (remote != null)
		{
			PlayerSync.ResetRemoteForRoom(targetEpoch, safePos);
		}

		GameManager.GetInstance()?.CameraSnapToPosition(local.transform.position);
		Slots.PruneRemoteCameraTargets();
		_doorImmuneUntil = Time.unscaledTime + (float)RoomTransitionStateMachine.DefaultDoorImmunitySeconds;
		PlayerSync.FlushBufferedSnapshot();

		float moved = (local.transform.position - wasAt).magnitude;
		bool hasManager = LocationManager.LocationManagers.ContainsKey(destination);
		// Report destination accurately (fixes BUG-20 stale PlayerFarming.Location log).
		MpLog.Info($"placed at {destination} from {from} ({mode}): manager={hasManager}, moved {moved:0.0}u{(clamped ? " [clamped]" : "")}");

		FlightRecorder.RecordEvent("room_placed", new Dictionary<string, object>
		{
			["dest"] = destination.ToString(),
			["from"] = from.ToString(),
			["mode"] = mode.ToString(),
			["clamped"] = clamped
		});
	}
}
