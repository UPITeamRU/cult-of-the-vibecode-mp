using System;
using System.Collections;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class Checkpoints
{
	private const byte RoomSwitch = 0;

	private const byte InPosition = 1;

	private const float HoldSeconds = 15f;

	private const float InPositionSeconds = 10f;

	private static int _sent;

	private static int _reached;

	private static int _passed;

	private static float _peerInPositionAt = -100f;

	private static float _usedInPositionAt = -100f;

	private static float _sentInPositionAt = -100f;

	public static bool Replayer
	{
		get
		{
			if (MpSession.Connected)
			{
				if (!RitualSync.ReplayActive)
				{
					return RoutineReplay.Active != null;
				}
				return true;
			}
			return false;
		}
	}

	private static bool Owner
	{
		get
		{
			if (MpSession.Connected)
			{
				if (!RitualSync.LocalActive)
				{
					return RoutineReplay.HostActive;
				}
				return true;
			}
			return false;
		}
	}

	public static void Register()
	{
		MpSession.Register(MsgId.Checkpoint, OnCheckpoint);
		MpSession.OnStopped += () =>
		{
			_sent = 0;
			ReplayStarted();
		};
	}

	public static void OwnerStarted()
	{
		_sent = 0;
	}

	public static void ReplayStarted()
	{
		_reached = 0;
		_passed = 0;
		_peerInPositionAt = -100f;
		_usedInPositionAt = -100f;
	}

	private static void Send(byte kind, int index)
	{
		MpSession.Send(MsgId.Checkpoint, (NetWriter w) =>
		{
			w.WriteByte(kind);
			w.WriteInt(index);
		}, reliable: true);
	}

	public static void WrapTransition(ref Action callback)
	{
		Action original = callback;
		if (Replayer)
		{
			int index = ++_reached;
			callback = () =>
			{
				Hold(index, original);
			};
		}
		else
		{
			if (!Owner)
			{
				return;
			}
			int sent = ++_sent;
			callback = () =>
			{
				if (MpSession.Connected)
				{
					Send(0, sent);
				}
				original?.Invoke();
			};
		}
	}

	public static void FollowersChecked(ref bool inPosition)
	{
		float unscaledTime = Time.unscaledTime;
		// Host physically drives follower pathing even when Guest initiates a ritual or sermon.
		// Therefore Host is always authoritative for FollowersInPosition -> Guest!
		if (MpSession.IsClient && (Replayer || Owner))
		{
			if (!inPosition && !(_peerInPositionAt <= _usedInPositionAt) && !(unscaledTime - _peerInPositionAt > 10f))
			{
				_usedInPositionAt = _peerInPositionAt;
				inPosition = true;
				MpLog.Info(MpSession.PeerName + "'s followers are in place; ours follow");
			}
		}
		else if (MpSession.IsHost && inPosition && (Owner || Replayer) && !(unscaledTime - _sentInPositionAt < 1f))
		{
			_sentInPositionAt = unscaledTime;
			Send(1, 0);
		}
	}

	private static void Hold(int index, Action original)
	{
		if (_passed >= index || NetRunner.Instance == null)
		{
			original?.Invoke();
		}
		else
		{
			NetRunner.Instance.StartCoroutine(HoldUntilPassed(index, original));
		}
	}

	private static IEnumerator HoldUntilPassed(int index, Action original)
	{
		float until = Time.unscaledTime + 15f;
		MpLog.Info($"room switch {index} reached before {MpSession.PeerName}; waiting for them");
		while (_passed < index && Replayer && Time.unscaledTime < until)
		{
			yield return null;
		}
		if (_passed < index)
		{
			MpLog.Warn($"room switch {index}: {MpSession.PeerName} never got there; going on");
		}
		original?.Invoke();
	}

	private static void OnCheckpoint(NetReader reader)
	{
		byte b = reader.ReadByte();
		int num = reader.ReadInt();
		if (b == 1)
		{
			_peerInPositionAt = Time.unscaledTime;
		}
		else if (num > _passed)
		{
			_passed = num;
		}
	}
}
