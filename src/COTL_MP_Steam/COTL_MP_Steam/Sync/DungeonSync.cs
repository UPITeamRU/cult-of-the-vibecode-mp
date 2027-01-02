using System;
using System.Collections;
using System.Collections.Generic;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.UI;
using HarmonyLib;
using Lamb.UI;
using MMBiomeGeneration;
using MMRoomGeneration;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class DungeonSync
{
	internal static bool ReplayingRoom;
	internal static bool InPlacePlayer;

	internal static readonly RoomTransitionStateMachine Transitions = new RoomTransitionStateMachine();

	private static bool _bypass;

	private static bool _haveSeed;

	private static int _seed;

	private static int _seedRooms;

	private static bool _seedOverrideWalk;

	private static List<BiomeGenerator.OverrideRoom> _seedOverrides;

	private static int _seedFloor;

	private static int _seedLayer;

	private static int _seedEndless;

	private static BiomeGenerator _waiting;

	private static BiomeGenerator _generated;

	private static int _lastGeneratedSeed;

	private static int _lastGeneratedFloor = -1;

	private static float _waitingSince;

	private static float _seedArrivedAt;

	private const float SeedTimeoutSeconds = 20f;

	private const float AutoRegenerateSeconds = 8f;

	private static bool _replayingCompletion;

	private static bool _completedRoom;

	private static bool _completedCombat;

	private static bool _completedDoorsDown;

	private static int _completedX;

	private static int _completedY;

	private static uint _completedEpoch;

	private const float ArrivalStallSeconds = 2.5f;

	private const float ArrivalWatchSeconds = 20f;

	private static RoomChangeCommand? _activeGuestCmd;
	private static RoomChangeCommand? _pendingHostSpawn;
	private static float _guestDeadline;
	private static bool _changeStarted;
	private static int _sceneGeneration;
	private static Vector3 _guestPrevPosBeforePlace;
	private static float _nextGuestDoorReqAt;
	private static float _nextGuestDoorPingAt;

	// Host deduplication across ChangeRoom(int,int) and ChangeRoom(Vector2Int)
	private static int _lastHostSentFrame = -1;
	private static int _lastHostSentX = int.MinValue;
	private static int _lastHostSentY = int.MinValue;
	private static bool _hostAwaitingPlacePlayer;
	private static float _hostPlaceStartedAt;

	public static bool IsGuestTransitioning => MpSession.IsClient && Transitions.Phase != RoomTransitionPhase.Idle;

	public static bool IsHostTransitioning => MpSession.IsHost && _hostAwaitingPlacePlayer && (Time.unscaledTime - _hostPlaceStartedAt < 5f);

	public static bool IsDoorImmune => PartyArrival.Waiting || Transitions.IsDoorImmune(Time.unscaledTime);

	public static bool IsHostInDoorImmunity() => MpSession.IsHost && Transitions.IsDoorImmune(Time.unscaledTime);

	public static bool ShouldBufferSnapshot(uint epoch) => Transitions.ShouldBufferSnapshot(epoch);

	private static float _nextReopenAt;
	private static int _reopenAttempts;

	public static bool IsCurrentRoomCompleted()
	{
		if (!_completedRoom)
		{
			return false;
		}
		BiomeGenerator instance = BiomeGenerator.Instance;
		if (instance == null)
		{
			return false;
		}
		return instance.CurrentX == _completedX && instance.CurrentY == _completedY && _completedEpoch == MpSession.RoomEpoch;
	}

	public static bool IsCurrentRoomDoorsOpenCompleted()
	{
		return _completedDoorsDown && IsCurrentRoomCompleted();
	}

	public static void ResetForScene(uint newEpoch)
	{
		_sceneGeneration++;
		_changeStarted = false;
		_pendingHostSpawn = null;
		_generated = _waiting = null;
		_haveSeed = false;
		Transitions.Reset(default, newEpoch);
		_activeGuestCmd = null;
		_completedRoom = false;
		_completedDoorsDown = false;
		_nextReopenAt = 0f;
		_reopenAttempts = 0;
		_lastHostSentFrame = -1;
		_lastHostSentX = int.MinValue;
		_lastHostSentY = int.MinValue;
		_hostAwaitingPlacePlayer = false;
		_lastGeneratedFloor = -1;
		RoomRandom.Reset();
	}

	public static void Register()
	{
		MpSession.Register(MsgId.DungeonSeed, OnSeed);
		MpSession.Register(MsgId.RoomChange, OnRoomChange);
		MpSession.Register(MsgId.RoomCompleted, OnRoomCompleted);
		MpSession.Register(MsgId.RoomAck, OnRoomAck);
		MpSession.Register(MsgId.RoomRequest, OnRoomRequest);
		MpSession.OnTick += Watchdog;
		MpSession.OnStopped += () =>
		{
			ResetForScene(1);
			InPlacePlayer = ReplayingRoom = false;
			_nextGuestDoorReqAt = _nextGuestDoorPingAt = 0;
		};
		FlightRecorder.GetTransitionPhase = () =>
		{
			if (MMTransition.IsPlaying)
			{
				return "transitioning";
			}
			return Transitions.Phase.ToString().ToLowerInvariant();
		};
		FlightRecorder.GetActiveRoomBounds = GetActiveRoomBounds;
		MpSession.OnStopped += WalkableRoom.Reset;
	}

	public static RoomBounds2D GetActiveRoomBounds() => WalkableRoom.Current();

	public static bool BeforeGenerate(BiomeGenerator generator, ref IEnumerator routine)
	{
		if (_bypass || !MpSession.Active)
		{
			return true;
		}
		if (MpSession.IsHost)
		{
			if (MpSession.Connected)
			{
				SendSeed(generator);
			}
			return true;
		}
		if (_haveSeed)
		{
			_haveSeed = false;
			if (_generated == generator && _lastGeneratedSeed == _seed && _lastGeneratedFloor == _seedFloor)
			{
				MpLog.Info($"skipping duplicate dungeon generation for floor {_seedFloor} seed {_seed}");
				routine = Nothing();
				return false;
			}
			if (GameManager.CurrentDungeonFloor != _seedFloor)
			{
				MpLog.Info($"floor drifted to {GameManager.CurrentDungeonFloor} before generating; the host is on {_seedFloor}");
			}
			GameManager.CurrentDungeonFloor = _seedFloor;
			GameManager.CurrentDungeonLayer = _seedLayer;
			GameManager.DungeonEndlessLevel = _seedEndless;
			generator.Seed = _seed;
			generator.NumberOfRooms = _seedRooms;
			generator.OverrideRandomWalk = _seedOverrideWalk;
			generator.OverrideRooms = _seedOverrides;
			_generated = generator;
			_lastGeneratedSeed = _seed;
			_lastGeneratedFloor = _seedFloor;
			MpLog.Info($"generating the host's dungeon from seed {_seed}");
			return true;
		}
		_waiting = generator;
		_waitingSince = Time.realtimeSinceStartup;
		routine = Nothing();
		MpLog.Info("waiting for the host's dungeon seed");
		return false;
	}

	internal static void TriggerPendingFloorRegenerateNow()
	{
		if (!MpSession.IsClient || !MpSession.Connected)
		{
			return;
		}
		if (_haveSeed && _generated != null && _generated == BiomeGenerator.Instance)
		{
			if (_lastGeneratedSeed == _seed && _lastGeneratedFloor == _seedFloor)
			{
				_haveSeed = false;
				return;
			}
			MpLog.Info($"immediately regenerating floor {_seedFloor} from host seed {_seed}");
			_seedArrivedAt = Time.realtimeSinceStartup;
			_generated.Regenerate(null);
		}
		else if (_haveSeed)
		{
			// Expire the watchdog grace so Watchdog triggers as soon as BiomeGenerator is ready
			_seedArrivedAt = Time.realtimeSinceStartup - AutoRegenerateSeconds;
		}
	}

	private static void Watchdog()
	{
		if (MpSession.IsClient)
		{
			if (IsGuestTransitioning)
			{
				if (Time.realtimeSinceStartup >= _guestDeadline)
					CancelPlacement(Transitions.PendingEpoch, "room generation timed out");
				else if (!_activeGuestCmd.HasValue && !SceneSync.HasPending && !MMTransition.IsPlaying &&
					BiomeGenerator.Instance != null && Transitions.ActiveCommand.HasValue)
					StartGuestRoomTransition(Transitions.ActiveCommand.Value);
			}
			ReopenIfSealedAfterCompletion();
			if (_haveSeed && _generated != null && _generated == BiomeGenerator.Instance && Time.realtimeSinceStartup - _seedArrivedAt > AutoRegenerateSeconds)
			{
				if (_lastGeneratedSeed == _seed && _lastGeneratedFloor == _seedFloor)
				{
					_haveSeed = false;
					return;
				}
				MpLog.Info("nothing consumed the host's new floor seed; regenerating now");
				_seedArrivedAt = Time.realtimeSinceStartup;
				_generated.Regenerate(null);
			}
			else if (_waiting != null && Time.realtimeSinceStartup - _waitingSince >= SeedTimeoutSeconds)
			{
				_waiting = null;
				MpSession.Stop("the dungeon did not sync with the host", hostGone: true);
			}
		}
	}

	private static IEnumerator Nothing()
	{
		yield break;
	}

	private static void SendSeed(BiomeGenerator generator)
	{
		int seed = generator.Seed;
		int floor = GameManager.CurrentDungeonFloor;
		int layer = GameManager.CurrentDungeonLayer;
		int endless = GameManager.DungeonEndlessLevel;
		int location = (int)generator.DungeonLocation;
		int rooms = generator.NumberOfRooms;
		List<string> used = new List<string>(BiomeGenerator.UsedEncounters ?? new List<string>());
		bool overrideWalk = generator.OverrideRandomWalk;
		List<BiomeGenerator.OverrideRoom> overrides = new List<BiomeGenerator.OverrideRoom>(generator.OverrideRooms ?? new List<BiomeGenerator.OverrideRoom>());
		MpSession.Send(MsgId.DungeonSeed, (NetWriter w) =>
		{
			w.WriteInt(seed);
			w.WriteInt(floor);
			w.WriteInt(layer);
			w.WriteInt(endless);
			w.WriteInt(location);
			w.WriteInt(rooms);
			w.WriteUShort((ushort)used.Count);
			foreach (string item in used)
			{
				w.WriteString(item);
			}
			w.WriteBool(overrideWalk);
			w.WriteUShort((ushort)overrides.Count);
			foreach (BiomeGenerator.OverrideRoom item2 in overrides)
			{
				w.WriteInt(item2.x);
				w.WriteInt(item2.y);
				w.WriteByte((byte)item2.North);
				w.WriteByte((byte)item2.East);
				w.WriteByte((byte)item2.South);
				w.WriteByte((byte)item2.West);
				w.WriteByte((byte)item2.Generated);
				w.WriteString(item2.PrefabPath ?? "");
				w.WriteBool(item2.RoomActive);
			}
		}, reliable: true);
		MpLog.Info($"sent dungeon seed {seed} for floor {floor} ({overrides.Count} override rooms)");
	}

	private static void OnSeed(NetReader reader)
	{
		if (!MpSession.IsClient)
		{
			return;
		}
		int num = reader.ReadInt();
		int num2 = reader.ReadInt();
		int num3 = reader.ReadInt();
		int num4 = reader.ReadInt();
		int num5 = reader.ReadInt();
		FollowerLocation followerLocation = (FollowerLocation)ApiParity.FromWire("FollowerLocation", num5);
		if (followerLocation != (FollowerLocation)num5)
		{
			MpLog.Info($"dungeon location {num5} on the host is {(int)followerLocation} here");
		}
		int num6 = reader.ReadInt();
		ushort num7 = reader.ReadUShort();
		List<string> list = new List<string>(num7);
		for (int i = 0; i < num7; i++)
		{
			list.Add(reader.ReadString());
		}
		bool flag = reader.ReadBool();
		ushort num8 = reader.ReadUShort();
		List<BiomeGenerator.OverrideRoom> list2 = new List<BiomeGenerator.OverrideRoom>(num8);
		for (int j = 0; j < num8; j++)
		{
			list2.Add(new BiomeGenerator.OverrideRoom
			{
				x = reader.ReadInt(),
				y = reader.ReadInt(),
				North = (GenerateRoom.ConnectionTypes)reader.ReadByte(),
				East = (GenerateRoom.ConnectionTypes)reader.ReadByte(),
				South = (GenerateRoom.ConnectionTypes)reader.ReadByte(),
				West = (GenerateRoom.ConnectionTypes)reader.ReadByte(),
				Generated = (BiomeGenerator.FixedRoom.Generate)reader.ReadByte(),
				PrefabPath = reader.ReadString(),
				RoomActive = reader.ReadBool()
			});
		}
		GameManager.CurrentDungeonFloor = num2;
		GameManager.CurrentDungeonLayer = num3;
		GameManager.DungeonEndlessLevel = num4;
		BiomeGenerator.UsedEncounters = list;
		if (_waiting != null)
		{
			BiomeGenerator waiting = _waiting;
			_waiting = null;
			waiting.DungeonLocation = followerLocation;
			waiting.NumberOfRooms = num6;
			waiting.OverrideRandomWalk = flag;
			waiting.OverrideRooms = list2;
			waiting.Seed = num;
			_generated = waiting;
			_lastGeneratedSeed = num;
			_lastGeneratedFloor = num2;
			RunGenerate(waiting);
			MpLog.Info($"generating the host's dungeon from seed {num}");
		}
		else
		{
			_seed = num;
			_seedRooms = num6;
			_seedOverrideWalk = flag;
			_seedOverrides = list2;
			_seedFloor = num2;
			_seedLayer = num3;
			_seedEndless = num4;
			_haveSeed = true;
			_seedArrivedAt = Time.realtimeSinceStartup;
			MpLog.Info($"host moved to floor {num2}; seed {num} ready for our next generation");
		}
	}

	private static void RunGenerate(BiomeGenerator generator)
	{
		_bypass = true;
		try
		{
			IEnumerator routine = (IEnumerator)AccessTools.Method(typeof(BiomeGenerator), "GenerateRoutine").Invoke(generator, null);
			generator.StartCoroutine(routine);
		}
		finally
		{
			_bypass = false;
		}
	}

	public static void HostRoomCompleted(bool wasCombatRoom, bool doorsDown)
	{
		if (MpSession.IsHost && MpSession.Connected && !_replayingCompletion)
		{
			uint epoch = MpSession.RoomEpoch;
			MpSession.Send(MsgId.RoomCompleted, (NetWriter w) =>
			{
				w.WriteUInt(epoch);
				w.WriteBool(wasCombatRoom);
				w.WriteBool(doorsDown);
			}, reliable: true);
		}
	}

	private static void OnRoomCompleted(NetReader reader)
	{
		uint epoch = reader.ReadUInt();
		bool completedCombat = reader.ReadBool();
		bool completedDoorsDown = reader.ReadBool();
		if (!MpSession.IsClient)
		{
			return;
		}
		if (!SyncMutants.DisableRoomTransitionEpoch && epoch != MpSession.RoomEpoch)
		{
			return;
		}
		BiomeGenerator instance = BiomeGenerator.Instance;
		_completedRoom = instance != null;
		_completedX = ((instance != null) ? instance.CurrentX : 0);
		_completedY = ((instance != null) ? instance.CurrentY : 0);
		_completedEpoch = epoch;
		_completedCombat = completedCombat;
		_completedDoorsDown = completedDoorsDown;
		_nextReopenAt = 0f;
		_reopenAttempts = 0;
		if (!RoomLockController.DoorsOpen)
		{
			ReplayCompletion();
		}
	}

	private static void ReplayCompletion()
	{
		_replayingCompletion = true;
		try
		{
			RoomLockController.RoomCompleted(_completedCombat, _completedDoorsDown);
		}
		finally
		{
			_replayingCompletion = false;
		}
	}

	private static void ReopenIfSealedAfterCompletion()
	{
		// Only reopen doors when Host actually dropped doors (_completedDoorsDown == true).
		// Boss rooms & EnemyRoundsBase often call RoomCompleted(wasCombatRoom: true, doorsDown: false),
		// which intentionally leaves DoorsOpen == false and must NEVER spin at 60 FPS!
		if (!_completedRoom || !_completedDoorsDown || RoomLockController.DoorsOpen)
		{
			return;
		}
		BiomeGenerator instance = BiomeGenerator.Instance;
		if (instance == null)
		{
			return;
		}
		if (instance.CurrentX != _completedX || instance.CurrentY != _completedY || _completedEpoch != MpSession.RoomEpoch)
		{
			_completedRoom = false;
			_completedDoorsDown = false;
			_reopenAttempts = 0;
			return;
		}
		if (_reopenAttempts >= 3 || Time.unscaledTime < _nextReopenAt)
		{
			return;
		}
		RoomLockController entranceLock = Door.GetEntranceDoor()?.RoomLockController;
		bool lockEntrance = GenerateRoom.Instance != null && GenerateRoom.Instance.LockEntranceBehindPlayer;
		List<RoomLockController> sealedOpenable = null;
		foreach (RoomLockController rlc in RoomLockController.RoomLockControllers)
		{
			if (rlc == null || rlc.Open || rlc.ForcedLocked)
			{
				continue;
			}
			if (lockEntrance && rlc == entranceLock)
			{
				continue;
			}
			(sealedOpenable ?? (sealedOpenable = new List<RoomLockController>())).Add(rlc);
		}
		if (sealedOpenable == null || sealedOpenable.Count == 0)
		{
			return;
		}
		_reopenAttempts++;
		_nextReopenAt = Time.unscaledTime + 0.5f;
		MpLog.Info($"the doors shut again after the host had cleared this room; opening {sealedOpenable.Count} door(s)");
		for (int i = 0; i < sealedOpenable.Count; i++)
		{
			sealedOpenable[i].DoorDown();
		}
	}

	public static void HostRoomChanged(int prevX, int prevY)
	{
		if (!MpSession.IsHost || !MpSession.Connected || BiomeGenerator.Instance == null)
		{
			return;
		}
		int x = BiomeGenerator.Instance.CurrentX;
		int y = BiomeGenerator.Instance.CurrentY;

		// Deduplicate dual ChangeRoom(int,int) / ChangeRoom(Vector2Int) postfixes in same frame/target.
		if (!SyncMutants.DisableRoomTransitionEpoch &&
			Time.frameCount == _lastHostSentFrame && x == _lastHostSentX && y == _lastHostSentY)
		{
			return;
		}

		if (Transitions.CurrentEpoch < MpSession.RoomEpoch)
		{
			Transitions.Reset(new RoomCoord(prevX, prevY), MpSession.RoomEpoch);
		}

		bool teleport = BiomeGenerator.Instance.IsTeleporting;
		bool special = teleport || Math.Abs((long)x - prevX) + Math.Abs((long)y - prevY) != 1;
		EntryDirection entryDir = teleport ? EntryDirection.Center :
			RoomTransitionStateMachine.InferEntryDirection(prevX, prevY, x, y);
		Vector3 hostPos = Slots.Local != null ? Slots.Local.transform.position : Vector3.zero;
		RoomChangeCommand? maybeCmd = Transitions.BeginHostRoomChange(
			new RoomCoord(x, y),
			entryDir,
			new NetVec3(hostPos.x, hostPos.y, hostPos.z),
			new NetVec3(hostPos.x, hostPos.y, hostPos.z),
			Time.unscaledTime,
			force: special && new RoomCoord(x, y) != Transitions.CurrentRoom);

		if (!maybeCmd.HasValue)
		{
			return;
		}

		_lastHostSentFrame = Time.frameCount;
		_lastHostSentX = x;
		_lastHostSentY = y;
		_hostAwaitingPlacePlayer = true;
		_hostPlaceStartedAt = Time.unscaledTime;

		uint epoch = maybeCmd.Value.Epoch;
		MpSession.SetRoomEpoch(epoch);

		var command = new RoomChangeCommand(epoch, new RoomCoord(x, y), entryDir, default, default,
			new RoomCoord(prevX, prevY), teleport, special);
		// A teleport's target is only known after vanilla has placed the host.
		_pendingHostSpawn = special ? command : null;
		if (!special) SendRoomChange(command, default);
	}

	private static void SendRoomChange(RoomChangeCommand cmd, Vector3 hostSpawn)
	{
		uint epoch = cmd.Epoch;
		int x = cmd.Target.X, y = cmd.Target.Y;
		MpSession.Send(MsgId.RoomChange, (NetWriter w) =>
		{
			w.WriteUInt(epoch);
			w.WriteInt(x);
			w.WriteInt(y);
			w.WriteInt(cmd.Previous.X);
			w.WriteInt(cmd.Previous.Y);
			w.WriteByte((byte)cmd.EntryDirection);
			w.WriteBool(cmd.Teleport);
			w.WriteBool(cmd.HasHostSpawn);
			if (cmd.HasHostSpawn) w.WriteVector3(hostSpawn);
		}, reliable: true);

		FlightRecorder.RecordEvent("room_change_sent", new Dictionary<string, object>
		{
			["epoch"] = epoch,
			["tx"] = x,
			["ty"] = y,
			["dir"] = cmd.EntryDirection.ToString()
		});
	}

	private static void OnRoomChange(NetReader reader)
	{
		uint epoch = reader.ReadUInt();
		int x = reader.ReadInt();
		int y = reader.ReadInt();
		int prevX = reader.ReadInt();
		int prevY = reader.ReadInt();
		EntryDirection entryDir = (EntryDirection)reader.ReadByte();
		bool teleport = reader.ReadBool();
		bool hasSpawn = reader.ReadBool();
		NetVec3 hostSpawn = hasSpawn ? reader.ReadNetVec3() : default;

		if (!MpSession.IsClient || epoch <= MpSession.RoomEpoch)
		{
			return;
		}

		var cmd = new RoomChangeCommand(
			epoch,
			new RoomCoord(x, y),
			entryDir,
			hostSpawn, default, new RoomCoord(prevX, prevY), teleport, hasSpawn);

		if (!Transitions.OnHostRoomChange(cmd, Time.unscaledTime, out RoomChangeCommand toExecute))
		{
			return;
		}

		_guestDeadline = Time.realtimeSinceStartup + ArrivalWatchSeconds;
		if (!MMTransition.IsPlaying && !SceneSync.HasPending && BiomeGenerator.Instance != null)
			StartGuestRoomTransition(toExecute);
	}

	private static void CancelPlacement(uint epoch, string reason)
	{
		if (!Transitions.CancelGuestPlacement(epoch, out RoomChangeCommand? next)) return;
		MpLog.Warn($"cancelled guest room {epoch}: {reason}");
		bool ownFade = _activeGuestCmd.HasValue;
		_activeGuestCmd = null;
		_changeStarted = false;
		if (next.HasValue) _guestDeadline = Time.realtimeSinceStartup + ArrivalWatchSeconds;
		if (!ownFade || SceneSync.HasPending) return;
		MpSession.SetRoomEpoch(Transitions.CurrentEpoch);
		if (MMTransition.IsPlaying) MMTransition.ResumePlay();
		if (Slots.Local != null && !MMConversation.isPlaying && UIMenuBase.ActiveMenus.Count == 0)
		{
			PlayerFarming.SetCollidersActive(collidersActive: true);
			PlayerFarming.SetStateForAllPlayers();
		}
	}

	private static void StartGuestRoomTransition(RoomChangeCommand cmd)
	{
		int generation = _sceneGeneration;
		_activeGuestCmd = cmd;
		_changeStarted = false;
		_completedRoom = false;
		_completedDoorsDown = false;
		_reopenAttempts = 0;
		MpSession.SetRoomEpoch(cmd.Epoch);
		// Close any active non-bark dialogue before switching dungeon rooms so MMConversation.isPlaying
		// and LetterBox cannot stay permanently latched after the old room's speaker is destroyed.
		if (MMConversation.isPlaying && !MMConversation.isBark)
		{
			try
			{
				if (MMConversation.mmConversation != null)
				{
					MMConversation.mmConversation.CloseImmediately();
				}
				MMConversation.ClearConversation();
				LetterBox.Hide(ShowHUD: true);
				ConversationSync.ResetLocalState();
			}
			catch (Exception ex)
			{
				MpLog.Warn("closing active conversation before room transition: " + ex.Message);
			}
		}
		FlightRecorder.RecordEvent("room_change_recv", new Dictionary<string, object>
		{
			["epoch"] = cmd.Epoch,
			["tx"] = cmd.Target.X,
			["ty"] = cmd.Target.Y,
			["dir"] = cmd.EntryDirection.ToString()
		});
		MpLog.Info($"following the host to room {cmd.Target.X},{cmd.Target.Y} (epoch {cmd.Epoch}, entry {cmd.EntryDirection})");

		PlayerFarming.SetCollidersActive(collidersActive: false);
		PlayerFarming.SetStateForAllPlayers(StateMachine.State.InActive);
		MMTransition.Play(MMTransition.TransitionType.ChangeRoom, MMTransition.Effect.BlackFade, MMTransition.NO_SCENE, 0.45f, "", Change);

		void Change()
		{
			if (generation != _sceneGeneration || _activeGuestCmd?.Epoch != cmd.Epoch) return;
			if (BiomeGenerator.Instance == null || BiomeRoom.GetRoom(cmd.Target.X, cmd.Target.Y) == null)
			{
				CancelPlacement(cmd.Epoch, "destination missing");
				return;
			}
			ReplayingRoom = true;
			try
			{
				_changeStarted = true;
				BiomeGenerator.Instance.PrevCurrentX = cmd.Previous.X;
				BiomeGenerator.Instance.PrevCurrentY = cmd.Previous.Y;
				BiomeGenerator.Instance.IsTeleporting = cmd.Teleport;
				BiomeGenerator.ChangeRoom(cmd.Target.X, cmd.Target.Y);
			}
			catch (Exception ex)
			{
				CancelPlacement(cmd.Epoch, ex.Message);
			}
			finally
			{
				ReplayingRoom = false;
			}
		}
	}

	/// <summary>
	/// Prefix on BiomeGenerator.PlacePlayer(): ensures vanilla places players[0] at the exact
	/// Host entry door and prevents MainPlayerPatches.LocalStaysMain from hijacking PositionAllPlayers
	/// to Goat's unmoved previous-room coordinates (fixes BUG-01!).
	/// </summary>
	public static void BeforePlacePlayer(BiomeGenerator bg)
	{
		InPlacePlayer = true;
		if (!MpSession.Active || bg == null)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		_guestPrevPosBeforePlace = local != null ? local.transform.position : Vector3.zero;

		if (MpSession.IsClient)
		{
			// Temporarily point PlayerFarming.Instance to players[0] (Lamb = bg.Player) so
			// Branch A, B, AND Branch C (which omits ResetMainPlayer!) all read the new door position.
			if (!SyncMutants.UsePreviousRoomGuestSpawn && PlayerFarming.players != null && PlayerFarming.players.Count > 0 && PlayerFarming.players[0] != null)
			{
				PlayerFarming.Instance = PlayerFarming.players[0];
			}
		}
	}

	/// <summary>
	/// Finalizer on BiomeGenerator.PlacePlayer(): restores local player as MainPlayer, resolves
	/// previous-room-independent in-bounds Guest spawn via the current floor outline,
	/// resets remote puppet smoother for the new epoch, prunes remote camera targets, and sends RoomAck.
	/// </summary>
	public static void AfterPlacePlayer(BiomeGenerator bg, bool succeeded)
	{
		try
		{
			if (!MpSession.Active || bg == null)
			{
				return;
			}

			PlayerFarming local = Slots.Local;
			PlayerFarming remote = Slots.Remote;

			if (!succeeded)
			{
				if (MpSession.IsClient && local != null) PlayerFarming.Instance = local;
				if (_activeGuestCmd.HasValue) CancelPlacement(_activeGuestCmd.Value.Epoch, "PlacePlayer failed");
				return;
			}

			if (MpSession.IsClient)
			{
				if (local != null)
				{
					PlayerFarming.Instance = local;
				}

				if (IsGuestTransitioning && (!_changeStarted || !_activeGuestCmd.HasValue ||
					_activeGuestCmd.Value.Target != new RoomCoord(bg.CurrentX, bg.CurrentY))) return;
				RoomChangeCommand cmd = _activeGuestCmd ?? new RoomChangeCommand(
					MpSession.RoomEpoch,
					new RoomCoord(bg.CurrentX, bg.CurrentY),
					RoomTransitionStateMachine.InferEntryDirection(bg.PrevCurrentX, bg.PrevCurrentY, bg.CurrentX, bg.CurrentY),
					NetVec3.Zero,
					NetVec3.Zero);
				_activeGuestCmd = null;
				_changeStarted = false;

				Vector3 doorAnchor = bg.Player != null
					? bg.Player.transform.position
					: (local != null ? local.transform.position : Vector3.zero);
				if (cmd.HasHostSpawn)
					doorAnchor = new Vector3(cmd.HostSpawn.X, cmd.HostSpawn.Y, cmd.HostSpawn.Z);
				RoomBounds2D bounds = GetActiveRoomBounds();

				SpawnResolution res = SpawnPointResolver.ResolveGuestSpawn(
					new NetVec3(doorAnchor.x, doorAnchor.y, doorAnchor.z),
					cmd.EntryDirection,
					new NetVec3(_guestPrevPosBeforePlace.x, _guestPrevPosBeforePlace.y, _guestPrevPosBeforePlace.z),
					bounds,
					SpawnPointResolver.DefaultInset,
					SpawnPointResolver.DefaultMaxOffset, Slots.LocalIndex);

				Vector3 resolvedPos = new Vector3(res.Position.X, res.Position.Y, doorAnchor.z);
				resolvedPos = Slots.ClampToWalkableBounds(resolvedPos, out bool extraClamped, SpawnPointResolver.DefaultInset);
				bool wasClamped = res.WasClamped || extraClamped;

				if (local != null)
				{
					PlaceAndRepath(local, resolvedPos, Slots.LocalIndex >= 2);
				}

				// Snap camera cleanly to local Guest and strip remote CameraBone.
				if (local != null)
				{
					GameManager.GetInstance()?.CameraSnapToPosition(local.transform.position);
				}
				Slots.PruneRemoteCameraTargets();

				bool hasNext = Transitions.CompleteGuestRoomPlacement(
					cmd.Epoch,
					new RoomCoord(bg.CurrentX, bg.CurrentY),
					Time.unscaledTime,
					out RoomChangeCommand? nextCoalesced);

				uint ackEpoch = Transitions.CurrentEpoch;
				MpSession.SetRoomEpoch(ackEpoch);
				PlayerSync.ResetRemoteForRoom(ackEpoch, Slots.ClampToWalkableBounds(doorAnchor, out _, 0.5f));
				int curX = bg.CurrentX;
				int curY = bg.CurrentY;
				MpSession.Send(MsgId.RoomAck, (NetWriter w) =>
				{
					w.WriteUInt(ackEpoch);
					w.WriteInt(curX);
					w.WriteInt(curY);
					w.WriteVector3(resolvedPos);
				}, reliable: true);

				FlightRecorder.RecordEvent("room_placed", new Dictionary<string, object>
				{
					["dir"] = cmd.EntryDirection.ToString(),
					["clamped"] = wasClamped,
					["prev_pos"] = new[] { _guestPrevPosBeforePlace.x, _guestPrevPosBeforePlace.y },
					["resolved_pos"] = new[] { resolvedPos.x, resolvedPos.y }
				});
				if (wasClamped)
				{
					FlightRecorder.RecordEvent("spawn_clamped", new Dictionary<string, object>
					{
						["from"] = new[] { doorAnchor.x, doorAnchor.y },
						["to"] = new[] { resolvedPos.x, resolvedPos.y }
					});
				}

				if (hasNext && nextCoalesced.HasValue)
				{
					// Watchdog starts the next command only after this fade has finished.
					_guestDeadline = Time.realtimeSinceStartup + ArrivalWatchSeconds;
				}
				else
				{
					PlayerSync.FlushBufferedSnapshot();
					if (NetRunner.Instance != null)
						NetRunner.Instance.StartCoroutine(ReleaseIfArrivalStalls(curX, curY, ackEpoch));
				}
			}
			else if (MpSession.IsHost)
			{
				_hostAwaitingPlacePlayer = false;
				if (local != null)
				{
					Vector3 clampedHost = Slots.ClampToWalkableBounds(local.transform.position, out bool hostClamped, 0.5f);
					if (hostClamped) PlaceAndRepath(local, clampedHost);
					if (_pendingHostSpawn.HasValue && _pendingHostSpawn.Value.Epoch == MpSession.RoomEpoch)
					{
						SendRoomChange(_pendingHostSpawn.Value, clampedHost);
						_pendingHostSpawn = null;
					}
					if (remote != null)
					{
						PlayerSync.ResetRemoteForRoom(MpSession.RoomEpoch, clampedHost);
					}
				}
				Slots.PruneRemoteCameraTargets();
				FlightRecorder.RecordEvent("room_placed", new Dictionary<string, object>
				{
					["rx"] = bg.CurrentX,
					["ry"] = bg.CurrentY,
					["epoch"] = MpSession.RoomEpoch
				});
			}
		}
		finally
		{
			InPlacePlayer = false;
		}
	}

	/// <summary>
	/// Guest-initiated dungeon door request (BUG-09, gated by [Gameplay] GuestCanTriggerDoors).
	/// </summary>
	public static void GuestHitDoor(Door door)
	{
		if (!MpSession.IsClient || !MpSession.Connected || door == null || BiomeGenerator.Instance == null)
		{
			return;
		}
		if (MMTransition.IsPlaying || IsDoorImmune || IsGuestTransitioning || UIMenuBase.ActiveMenus.Count > 0)
		{
			return;
		}
		if (!RoomLockController.DoorsOpen)
		{
			return;
		}

		bool allowTrigger = Plugin.GuestCanTriggerDoors == null || Plugin.GuestCanTriggerDoors.Value;
		float now = Time.unscaledTime;

		if (door.ConnectionType == GenerateRoom.ConnectionTypes.NextLayer)
		{
			SceneSync.GuestRequestScene(3, "", (int)PlayerFarming.Location, door.transform.position, !allowTrigger);
			return;
		}

		if (allowTrigger)
		{
			if (now < _nextGuestDoorReqAt)
			{
				return;
			}
			_nextGuestDoorReqAt = now + 1f;
		}
		else
		{
			if (now < _nextGuestDoorPingAt)
			{
				return;
			}
			_nextGuestDoorPingAt = now + 3f;
			MpSession.Say($"asked {MpSession.PeerName} to go through the door");
		}

		Vector2Int dir = door.NextRoom;
		int targetX = BiomeGenerator.Instance.CurrentX + dir.x;
		int targetY = BiomeGenerator.Instance.CurrentY + dir.y;
		uint clientEpoch = MpSession.RoomEpoch;
		byte connType = (byte)door.ConnectionType;
		bool pingOnly = !allowTrigger;

		MpSession.Send(MsgId.RoomRequest, (NetWriter w) =>
		{
			w.WriteUInt(clientEpoch);
			w.WriteInt(targetX);
			w.WriteInt(targetY);
			w.WriteByte((byte)(sbyte)dir.x);
			w.WriteByte((byte)(sbyte)dir.y);
			w.WriteByte(connType);
			w.WriteBool(pingOnly);
		}, reliable: true);
	}

	private static void OnRoomRequest(NetReader reader)
	{
		uint clientEpoch = reader.ReadUInt();
		int targetX = reader.ReadInt();
		int targetY = reader.ReadInt();
		sbyte dirX = (sbyte)reader.ReadByte();
		sbyte dirY = (sbyte)reader.ReadByte();
		byte connType = reader.ReadByte();
		bool pingOnly = reader.ReadBool();

		if (!MpSession.IsHost || !MpSession.Connected || BiomeGenerator.Instance == null)
		{
			return;
		}
		if (pingOnly)
		{
			Toasts.Show(Tone.Info, "!", $"{MpSession.PeerName} wants to go through the door");
			MpLog.Info($"{MpSession.PeerName} pinged a dungeon door toward {targetX},{targetY}");
			return;
		}
		if (Plugin.GuestCanTriggerDoors != null && !Plugin.GuestCanTriggerDoors.Value)
		{
			Toasts.Show(Tone.Info, "!", $"{MpSession.PeerName} wants to go through the door");
			return;
		}
		if (clientEpoch != MpSession.RoomEpoch)
		{
			return;
		}
		bool combatLocked = !RoomLockController.DoorsOpen;
		bool busy = MMTransition.IsPlaying || UIMenuBase.ActiveMenus.Count > 0 || RitualSync.Active || ChoiceMenuSync.PeerChoosing;
		if (!Transitions.CanAcceptGuestDoorRequest(Time.unscaledTime, combatLocked, busy))
		{
			return;
		}

		BiomeRoom destRoom = BiomeRoom.GetRoom(targetX, targetY);
		if (destRoom == null)
		{
			return;
		}

		Vector2Int dirVec = new Vector2Int(dirX, dirY);
		Door matchingDoor = null;
		foreach (Door d in Door.Doors)
		{
			if (d != null && d.gameObject.activeInHierarchy && d.NextRoom == dirVec && d.ConnectionType != GenerateRoom.ConnectionTypes.False)
			{
				matchingDoor = d;
				break;
			}
		}
		if (matchingDoor == null || matchingDoor.Used)
		{
			return;
		}

		MpLog.Info($"{MpSession.PeerName} triggered dungeon door to {targetX},{targetY} (conn {(GenerateRoom.ConnectionTypes)connType})");
		PlayerFarming.SetCollidersActive(collidersActive: false);
		PlayerFarming.SetStateForAllPlayers(StateMachine.State.InActive);
		matchingDoor.Used = true;
		MMTransition.StopCurrentTransition();
		MMTransition.Play(MMTransition.TransitionType.ChangeRoom, MMTransition.Effect.BlackFade, MMTransition.NO_SCENE, 0.5f, "", () =>
		{
			if (BiomeGenerator.Instance != null)
			{
				BiomeGenerator.ChangeRoom(dirVec);
			}
		});
	}

	internal static void RequestEnemyResync()
	{
		if (!MpSession.IsClient || !MpSession.Connected)
		{
			return;
		}
		uint epoch = MpSession.RoomEpoch;
		BiomeGenerator bg = BiomeGenerator.Instance;
		int x = (bg != null) ? bg.CurrentX : 0;
		int y = (bg != null) ? bg.CurrentY : 0;
		Vector3 pos = (Slots.Local != null) ? Slots.Local.transform.position : Vector3.zero;
		MpSession.Send(MsgId.RoomAck, (NetWriter w) =>
		{
			w.WriteUInt(epoch);
			w.WriteInt(x);
			w.WriteInt(y);
			w.WriteVector3(pos);
		}, reliable: true);
	}

	private static void OnRoomAck(NetReader reader)
	{
		uint epoch = reader.ReadUInt();
		int x = reader.ReadInt();
		int y = reader.ReadInt();
		Vector3 guestPos = reader.ReadVector3();
		if (!MpSession.IsHost)
		{
			return;
		}
		Transitions.OnGuestRoomAck(epoch);
		EnemySync.ResendActiveSpawnsForEpoch(epoch);
		FlightRecorder.RecordEvent("room_ack_recv", new Dictionary<string, object>
		{
			["epoch"] = epoch,
			["x"] = x,
			["y"] = y,
			["guest_pos"] = new[] { guestPos.x, guestPos.y }
		});
	}

	// First-floor scripted walks can finish at the same vanilla goat marker.
	// Only adjust an idle extra guest once, when this room has all its snapshots.
	internal static IEnumerator SeparateStackedGuest(PlayerFarming player, uint epoch)
	{
		// Give newly attached puppets time to interpolate to their first targets.
		Vector3 initial = player.transform.position;
		yield return new WaitForSecondsRealtime(0.35f);
		if (!MpSession.Connected || MpSession.RoomEpoch != epoch || player == null || player != Slots.Local ||
			MMTransition.IsPlaying || SceneSync.HasPending || (player.transform.position - initial).sqrMagnitude > 0.01f)
			yield break;
		SeparateIfIdle(player);
	}

	private static void SeparateIfIdle(PlayerFarming local)
	{
		if (!MpSession.IsClient || Slots.LocalIndex < 2 || !GameManager.IsDungeon(PlayerFarming.Location) ||
			local.state == null || local.state.CURRENT_STATE != StateMachine.State.Idle || local.state.LockStateChanges ||
			local.GoToAndStopping || local.IsKnockedOut || MMConversation.isPlaying || LetterBox.IsPlaying ||
			UIMenuBase.ActiveMenus.Count > 0) return;
		PlayerFarming first = Slots.ForSlot(1);
		PlayerFarming host = Slots.ForSlot(0);
		if (first == null || host == null) return;
		PlayerPuppet puppet = first.GetComponent<PlayerPuppet>();
		if (puppet == null || !puppet.HasTarget || puppet.ActiveEpoch != MpSession.RoomEpoch) return;
		Vector3 pos = local.transform.position;
		if (Vector2.Distance(pos, puppet.TargetPosition) > 0.45f) return;
		RoomBounds2D bounds = GetActiveRoomBounds();
		if (bounds == null || !bounds.IsValid) return;
		Vector2 inward = (Vector2)pos - (Vector2)host.transform.position;
		Vector3 side = Mathf.Abs(inward.x) > Mathf.Abs(inward.y) ? Vector3.up : Vector3.right;
		Vector3 offset = side * (Slots.LocalIndex == 2 ? 0.95f : -0.95f);
		for (int step = 1; step <= 4; step++)
		{
			Vector3 point = pos + offset * (step / 4f);
			if (!bounds.Contains(new NetVec2(point.x, point.y), 0.35f)) return;
		}
		PlaceAndRepath(local, pos + offset);
		MpLog.Info($"separated stacked guest slot {Slots.LocalIndex} on arrival");
	}

	private static void PlaceAndRepath(PlayerFarming player, Vector3 position, bool separateGuest = false)
	{
		player.transform.position = position;
		if (player.unitObject == null) return;
		if (player.unitObject.rb != null) player.unitObject.rb.position = position;
		if (!player.GoToAndStopping) return;
		// givePath refreshes the path from the corrected position without touching EndOfPath,
		// GoToCallback or AbortGoToCallback (boss heal, tarot and encounter activation).
		Vector3 target = separateGuest ? position : Slots.ClampToWalkableBounds(player.forcePositionOnTimeoutTarget, out _);
		if ((target - position).sqrMagnitude > 25f)
			target = Slots.ClampToWalkableBounds(Vector3.MoveTowards(position, target, 1.25f), out _);
		player.forcePositionOnTimeoutTarget = target;
		player.unitObject.givePath(target);
	}

	private static IEnumerator ReleaseIfArrivalStalls(int x, int y, uint epoch)
	{
		float stalledSince = -1f;
		float deadline = Time.realtimeSinceStartup + ArrivalWatchSeconds;
		while (Time.realtimeSinceStartup < deadline)
		{
			yield return null;
			if (!MpSession.Connected || !MpSession.IsClient || MpSession.RoomEpoch != epoch)
			{
				break;
			}
			BiomeGenerator instance = BiomeGenerator.Instance;
			if (instance == null || instance.CurrentX != x || instance.CurrentY != y)
			{
				break;
			}
			PlayerFarming local = Slots.Local;
			if (local == null || local.state == null)
			{
				break;
			}
			GenerateRoom generateRoom = ((instance.CurrentRoom != null) ? instance.CurrentRoom.generateRoom : null);
			bool flag = generateRoom != null && generateRoom.GeneratedPathing && !MMTransition.IsPlaying;
			bool flag2 = local.state.CURRENT_STATE != StateMachine.State.InActive;
			if (flag & flag2)
			{
				break;
			}
			bool num = flag && !flag2 && !local.GoToAndStopping;
			GameManager instance2 = GameManager.GetInstance();
			bool flag3 = UIMenuBase.ActiveMenus.Count > 0 || MMConversation.isPlaying || (instance2 != null && instance2.IsPlayerInactiveInConversation());
			if (!num | flag3)
			{
				stalledSince = -1f;
				continue;
			}
			if (stalledSince < 0f)
			{
				stalledSince = Time.realtimeSinceStartup;
			}
			if (Time.realtimeSinceStartup - stalledSince < ArrivalStallSeconds)
			{
				continue;
			}
			MpLog.Info($"arrival in room {x},{y} never freed us; releasing the player safely");
			PlayerFarming.SetCollidersActive(collidersActive: true);
			PlayerFarming.SetStateForAllPlayers();
			Vector3 safe = Slots.ClampToWalkableBounds(local.transform.position, out bool clamped);
			if (clamped)
			{
				local.transform.position = safe;
			}
			Slots.PruneRemoteCameraTargets();
			break;
		}
	}
}
