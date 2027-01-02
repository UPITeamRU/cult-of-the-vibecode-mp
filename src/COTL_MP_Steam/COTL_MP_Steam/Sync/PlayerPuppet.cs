using System.Collections.Generic;
using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal sealed class PlayerPuppet : MonoBehaviour
{
	private readonly SnapshotSmoother _smoother = new SnapshotSmoother(
		snapDistance: 2.25f,
		followSharpness: 34f,
		maxLeadSeconds: 0.09f,
		maxSpeed: 18f,
		stopDeadband: 0.02f,
		velocityEmaAlpha: 0.35f,
		minSampleDt: 0.008f);

	private PlayerFarming _player;
	private int _lastSnapCount;
	private float _nextStaleLogAt;
	private uint? _animationSeq;
	private float _transitSeconds;

	internal bool BeginAnimation(uint seq)
	{
		if (_smoother.HasTarget && SnapshotSmoother.IsNewerSeq(_smoother.LastSeq, seq) &&
			(StateMachine.State)_smoother.LastState != StateMachine.State.CustomAnimation)
			return false;
		_animationSeq = seq;
		return true;
	}

	public Vector3 TargetPosition => ToUnity(_smoother.TargetPosition);
	public Vector2 SmoothedVelocity => new Vector2(_smoother.SmoothedVelocity.X, _smoother.SmoothedVelocity.Y);
	public uint ActiveEpoch => _smoother.ActiveEpoch;
	public bool HasTarget => _smoother.HasTarget;

	public static PlayerPuppet Attach(PlayerFarming player)
	{
		PlayerPuppet playerPuppet = player.GetComponent<PlayerPuppet>();
		if (playerPuppet == null)
		{
			playerPuppet = player.gameObject.AddComponent<PlayerPuppet>();
		}
		playerPuppet._player = player;
		playerPuppet._smoother.ResetForRoom(MpSession.RoomEpoch, ToNet(player.transform.position));
		playerPuppet._lastSnapCount = playerPuppet._smoother.SnapCount;
		if (player.state != null)
		{
			player.state.LockStateChanges = true;
		}
		Slots.PruneRemoteCameraTargets();
		return playerPuppet;
	}

	public static void Detach(PlayerFarming player)
	{
		if (player == null)
		{
			return;
		}
		PlayerPuppet component = player.GetComponent<PlayerPuppet>();
		if (!(component == null))
		{
			if (player.state != null)
			{
				player.state.LockStateChanges = false;
			}
			Object.Destroy(component);
		}
	}

	public static void Relock(PlayerFarming player)
	{
		if (!(player == null) && !(player.state == null) && !(player.GetComponent<PlayerPuppet>() == null))
		{
			player.state.LockStateChanges = true;
		}
	}

	public static void ForceState(PlayerFarming player, StateMachine.State state)
	{
		StateMachine stateMachine = ((player != null) ? player.state : null);
		if (!(stateMachine == null) && stateMachine.CURRENT_STATE != state)
		{
			bool lockStateChanges = stateMachine.LockStateChanges;
			stateMachine.LockStateChanges = false;
			try { stateMachine.CURRENT_STATE = state; }
			finally { stateMachine.LockStateChanges = lockStateChanges; }
		}
	}

	public void ResetForRoom(uint roomEpoch, Vector3 position)
	{
		_animationSeq = null;
		_smoother.ResetForRoom(roomEpoch, ToNet(position));
		_lastSnapCount = _smoother.SnapCount;
		TeleportImmediate(position);
	}

	private static RoomBounds2D MotionBounds(NetVec3 owner) =>
		SnapshotSmoother.PuppetBounds(DungeonSync.GetActiveRoomBounds(), owner, GameManager.IsDungeon(PlayerFarming.Location));

	public bool Apply(SnapshotSample sample, int roundTripMs)
	{
		RoomBounds2D bounds = MotionBounds(sample.Position);
		bool accepted = _smoother.Apply(sample, Time.unscaledTime, bounds);
		if (!accepted)
		{
			if (Time.unscaledTime >= _nextStaleLogAt)
			{
				_nextStaleLogAt = Time.unscaledTime + 1f;
				FlightRecorder.RecordEvent("snapshot_dropped_stale", new Dictionary<string, object>
				{
					["sample_epoch"] = sample.RoomEpoch,
					["active_epoch"] = _smoother.ActiveEpoch,
					["sample_seq"] = sample.Seq,
					["last_seq"] = _smoother.LastSeq
				});
			}
			return false;
		}

		_transitSeconds = Mathf.Clamp(roundTripMs * 0.0005f, 0f, 0.09f);
		if (_smoother.SnapCount != _lastSnapCount && !_player.GoToAndStopping)
		{
			_lastSnapCount = _smoother.SnapCount;
			TeleportImmediate(ToUnity(_smoother.CurrentPosition));
		}

		StateMachine state2 = _player != null ? _player.state : null;
		if (state2 != null)
		{
			state2.facingAngle = sample.Facing;
			state2.LookAngle = sample.Look;
			if (_animationSeq.HasValue && SnapshotSmoother.IsNewerSeq(sample.Seq, _animationSeq.Value))
				_animationSeq = null;
			if (!_player.GoToAndStopping && !_animationSeq.HasValue)
			{
				StateMachine.State desired = (StateMachine.State)sample.State;
				if (_player.playerController != null && _player.playerController.BlizzardAnims)
				{
					if (desired == StateMachine.State.Idle) desired = StateMachine.State.Idle_Winter;
					if (desired == StateMachine.State.Moving) desired = StateMachine.State.Moving_Winter;
				}
				ForceState(_player, desired);
			}
		}
		return true;
	}

	private void TeleportImmediate(Vector3 position)
	{
		transform.position = position;
		Rigidbody2D rigidbody2D = ((_player != null && _player.unitObject != null) ? _player.unitObject.rb : null);
		if (rigidbody2D != null)
		{
			rigidbody2D.velocity = Vector2.zero;
			rigidbody2D.position = position;
		}
	}

	// Apply the network pose after vanilla controllers and scripted Update calls.
	private void LateUpdate()
	{
		if (!_smoother.HasTarget)
		{
			return;
		}
		// Let local scripted GoToAndStop (e.g. room-entry walk-in callbacks on Lamb) complete without fighting the puppet.
		if (_player != null && _player.GoToAndStopping)
		{
			_smoother.ObserveScriptedPosition(ToNet(transform.position));
			if (_player.state != null && _player.state.CURRENT_STATE == StateMachine.State.InActive)
				ForceState(_player, StateMachine.State.Moving);
			return;
		}

		RoomBounds2D bounds = MotionBounds(_smoother.TargetPosition);
		NetVec3 stepped = _smoother.Step(Time.unscaledTime, Time.unscaledDeltaTime, bounds, _transitSeconds);
		TeleportImmediate(ToUnity(stepped));
	}

	private void FixedUpdate()
	{
		if (!_smoother.HasTarget)
		{
			return;
		}
		if (_player != null && _player.GoToAndStopping)
		{
			return;
		}
		Rigidbody2D rigidbody2D = ((_player != null && _player.unitObject != null) ? _player.unitObject.rb : null);
		if (rigidbody2D != null)
		{
			rigidbody2D.velocity = Vector2.zero;
			rigidbody2D.position = transform.position;
		}
	}

	private static NetVec3 ToNet(Vector3 v) => new NetVec3(v.x, v.y, v.z);
	private static Vector3 ToUnity(NetVec3 v) => new Vector3(v.X, v.Y, v.Z);
}
