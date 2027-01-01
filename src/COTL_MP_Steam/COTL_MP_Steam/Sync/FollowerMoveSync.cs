using System;
using System.Collections.Generic;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using MMTools;
using Spine;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class FollowerMoveSync
{
	private sealed class Target
	{
		public Vector3 Position;

		public float Facing;

		public float At;
	}

	private sealed class Desired
	{
		public string Name;

		public bool Loop;

		public bool Complete;
	}

	private const float Interval = 0.1f;

	private const float Sharpness = 10f;

	private const float SnapDistance = 4f;

	private const float StaleSeconds = 3f;

	private const float ResyncSeconds = 2f;

	private static readonly Dictionary<int, Target> Targets = new Dictionary<int, Target>();

	private static readonly Dictionary<int, string> LastAnimation = new Dictionary<int, string>();

	private static readonly Dictionary<int, float> LastTime = new Dictionary<int, float>();

	private static readonly Dictionary<int, Desired> Wanted = new Dictionary<int, Desired>();

	private static readonly Dictionary<int, float> LastSent = new Dictionary<int, float>();

	private static readonly Dictionary<int, TrackEntry> Pushed = new Dictionary<int, TrackEntry>();

	private static readonly Dictionary<int, string> LastPush = new Dictionary<int, string>();

	private static readonly Dictionary<int, float> PushedAt = new Dictionary<int, float>();

	private const float RestartCooldown = 0.1f;

	private const float ReassertCooldown = 0.5f;

	private static float _next;

	private static float _nextResync;

	private static uint _moveSeq;

	private static uint _lastMoveSeq;

	private static uint _lastMoveEpoch;

	internal static bool Replaying;

	private const int Tracks = 2;

	private static readonly HashSet<string> MissingLogged = new HashSet<string>();

	private static readonly HashSet<string> FightLogged = new HashSet<string>();

	private static readonly Dictionary<int, (Action callback, float since)> PathWaitStarted = new();

	private const float PathFailsafeSeconds = 3.5f;

	private static bool InSyncedLocation
	{
		get
		{
			FollowerLocation loc = PlayerFarming.Location;
			return loc == FollowerLocation.Base || loc == FollowerLocation.Church || loc == FollowerLocation.DoorRoom || loc == FollowerLocation.DLC_ShrineRoom;
		}
	}

	// Ordinary AI tasks also set _onPathComplete. They must not take over motion
	// from the host or run local arrival side effects on a mirrored follower.
	internal static bool DrivesLocalPath(Follower follower)
	{
		return FollowerCommandSync.IsLocalTarget(follower) ||
			(follower._onPathComplete != null && (RitualSync.Active || RoutineReplay.Active != null ||
				PlayerFarming.Location == FollowerLocation.Church ||
				follower.Brain?.CurrentTask is FollowerTask_ManualControl));
	}

	internal static void ResetForSave()
	{
		Targets.Clear();
		LastAnimation.Clear();
		LastTime.Clear();
		LastSent.Clear();
		Wanted.Clear();
		Pushed.Clear();
		LastPush.Clear();
		PushedAt.Clear();
		PathWaitStarted.Clear();
	}

	public static void Register()
	{
		MpSession.Register(MsgId.FollowerMove, OnMove);
		MpSession.Register(MsgId.FollowerAnim, OnAnim);
		MpSession.OnTick += Tick;
		MpSession.OnTick += ScanAnimations;
		MpSession.OnLateTick += LateTick;
		MpSession.OnStopped += () =>
		{
			Targets.Clear();
			LastAnimation.Clear();
			LastTime.Clear();
			LastSent.Clear();
			Wanted.Clear();
			Pushed.Clear();
			LastPush.Clear();
			PushedAt.Clear();
			FightLogged.Clear();
			PathWaitStarted.Clear();
			_moveSeq = 0u;
			_lastMoveSeq = 0u;
			_lastMoveEpoch = 0u;
		};
	}

	public static bool IsPuppet(Follower follower)
	{
		if (follower?.Brain?.Info != null)
		{
			return IsPuppetId(follower.Brain.Info.ID);
		}
		return false;
	}

	public static bool IsPuppetId(int id)
	{
		if (!MpSession.IsClient || !MpSession.Connected || !InSyncedLocation)
		{
			return false;
		}
		if (Targets.TryGetValue(id, out var value))
		{
			return _lastMoveEpoch == MpSession.RoomEpoch && Time.unscaledTime - value.At < StaleSeconds;
		}
		return false;
	}

	private static void Tick()
	{
		if (!MpSession.IsHost || !MpSession.Connected || !InSyncedLocation || Time.unscaledTime < _next)
		{
			return;
		}
		_next = Time.unscaledTime + 0.1f;
		List<Follower> followers = Follower.Followers;
		if (followers == null || followers.Count == 0)
		{
			return;
		}
		List<Follower> list = new List<Follower>(followers.Count);
		foreach (Follower item in followers)
		{
			if (!(item == null) && item.isActiveAndEnabled && item.Brain?.Info != null)
			{
				list.Add(item);
			}
		}
		if (list.Count == 0)
		{
			return;
		}
		uint seq = ++_moveSeq;
		uint epoch = MpSession.RoomEpoch;
		for (int i = 0; i < list.Count; i += 60)
		{
			List<Follower> slice = list.GetRange(i, Mathf.Min(60, list.Count - i));
			MpSession.Send(MsgId.FollowerMove, (NetWriter w) =>
			{
				w.WriteUInt(seq);
				w.WriteUInt(epoch);
				w.WriteUShort((ushort)slice.Count);
				foreach (Follower item2 in slice)
				{
					Vector3 position = item2.transform.position;
					w.WriteInt(item2.Brain.Info.ID);
					w.WriteFloat(position.x);
					w.WriteFloat(position.y);
					w.WriteFloat((item2.State != null) ? item2.State.facingAngle : 0f);
				}
			}, reliable: false);
		}
	}

	private static void ScanAnimations()
	{
		if (!MpSession.IsHost || !MpSession.Connected || !InSyncedLocation)
		{
			return;
		}
		List<Follower> followers = Follower.Followers;
		if (followers == null)
		{
			return;
		}
		bool flag = Time.unscaledTime >= _nextResync;
		if (flag)
		{
			_nextResync = Time.unscaledTime + 2f;
		}
		foreach (Follower item in followers)
		{
			if (item == null || !item.isActiveAndEnabled || item.Brain?.Info == null)
			{
				continue;
			}
			Spine.AnimationState animationState = ((item.Spine != null) ? item.Spine.AnimationState : null);
			if (animationState == null)
			{
				continue;
			}
			int id = item.Brain.Info.ID;
			for (int i = 0; i < 2; i++)
			{
				TrackEntry current2 = animationState.GetCurrent(i);
				string name = current2?.Animation?.Name ?? "";
				int key = id * 2 + i;
				float num = current2?.TrackTime ?? 0f;
				bool flag2 = LastAnimation.TryGetValue(key, out var value) && value == name;
				bool flag3 = flag2 && LastTime.TryGetValue(key, out var value2) && num < value2 - 0.01f;
				if (flag3 && LastSent.TryGetValue(key, out var value3) && Time.unscaledTime - value3 < 0.1f)
				{
					flag3 = false;
				}
				if (flag2 && !flag3 && !flag)
				{
					LastTime[key] = num;
					continue;
				}
				if (flag2 && !flag3)
				{
					Diagnostics.Count("followeranim-resync");
				}
				LastSent[key] = Time.unscaledTime;
				LastAnimation[key] = name;
				LastTime[key] = num;
				bool loop = current2?.Loop ?? false;
				int slot = i;
				bool again = flag3;
				bool complete = current2?.IsComplete ?? false;
				MpSession.Send(MsgId.FollowerAnim, (NetWriter w) =>
				{
					w.WriteInt(id);
					w.WriteByte((byte)slot);
					w.WriteString(name);
					w.WriteBool(loop);
					w.WriteBool(again);
					w.WriteBool(complete);
				}, reliable: true);
				Diagnostics.Count("followeranim-sent");
			}
		}
	}

	private static void OnMove(NetReader reader)
	{
		uint seq = reader.ReadUInt();
		uint epoch = reader.ReadUInt();
		ushort num = reader.ReadUShort();
		if (!MpSession.IsClient || epoch != MpSession.RoomEpoch)
		{
			for (int s = 0; s < num; s++)
			{
				reader.ReadInt();
				reader.ReadFloat();
				reader.ReadFloat();
				reader.ReadFloat();
			}
			return;
		}
		if (epoch == _lastMoveEpoch && _lastMoveSeq != 0u && seq < _lastMoveSeq && (_lastMoveSeq - seq) < 0x80000000u)
		{
			for (int s = 0; s < num; s++)
			{
				reader.ReadInt();
				reader.ReadFloat();
				reader.ReadFloat();
				reader.ReadFloat();
			}
			return;
		}
		if (epoch != _lastMoveEpoch)
		{
			Targets.Clear();
			PathWaitStarted.Clear();
			_lastMoveEpoch = epoch;
			_lastMoveSeq = seq;
		}
		else if (seq > _lastMoveSeq)
		{
			_lastMoveSeq = seq;
		}
		float unscaledTime = Time.unscaledTime;
		for (int i = 0; i < num; i++)
		{
			int key = reader.ReadInt();
			float x = reader.ReadFloat();
			float y = reader.ReadFloat();
			float facing = reader.ReadFloat();
			if (MpSession.IsClient)
			{
				if (!Targets.TryGetValue(key, out var value))
				{
					value = (Targets[key] = new Target());
				}
				value.Position = new Vector3(x, y, 0f);
				value.Facing = facing;
				value.At = unscaledTime;
			}
		}
	}

	private static void OnAnim(NetReader reader)
	{
		int num = reader.ReadInt();
		byte b = reader.ReadByte();
		string name = reader.ReadString();
		bool loop = reader.ReadBool();
		bool force = reader.ReadBool();
		bool complete = reader.ReadBool();
		if (MpSession.IsClient && b < 2)
		{
			int key = num * 2 + b;
			if (!Wanted.TryGetValue(key, out var value))
			{
				value = (Wanted[key] = new Desired());
			}
			value.Name = name;
			value.Loop = loop;
			value.Complete = complete;
			if (InSyncedLocation && !MMTransition.IsPlaying)
			{
				Follower f = Find(num);
				if (f != null && !DrivesLocalPath(f))
				{
					Apply(f, b, value, force);
				}
			}
		}
	}

	private static void Apply(Follower follower, int slot, Desired desired, bool force = false)
	{
		if (follower == null)
		{
			Diagnostics.Count("followeranim-nofollower");
			return;
		}
		Spine.AnimationState animationState = ((follower.Spine != null) ? follower.Spine.AnimationState : null);
		if (animationState == null || follower.Brain?.Info == null)
		{
			return;
		}
		int key = follower.Brain.Info.ID * 2 + slot;
		TrackEntry current = animationState.GetCurrent(slot);
		bool flag = (current != null && LastPush.TryGetValue(key, out var value) && value == desired.Name && Pushed.TryGetValue(key, out var value2) && value2 == current) || (current?.Animation?.Name ?? "") == desired.Name;
		if (flag && current == null)
		{
			return;
		}
		bool flag2 = flag && current != null && desired.Loop && current.IsComplete && !desired.Complete && !string.IsNullOrEmpty(desired.Name);
		if (flag && current != null)
		{
			if (current.Loop != desired.Loop)
			{
				current.Loop = desired.Loop;
			}
			if (force || flag2)
			{
				Replaying = true;
				try
				{
					current.TrackTime = 0f;
					current.Loop = desired.Loop;
				}
				finally
				{
					Replaying = false;
				}
				Diagnostics.Count(flag2 ? "followeranim-unfroze" : "followeranim-restart");
			}
			return;
		}
		if (!force && LastPush.TryGetValue(key, out var value3) && value3 == desired.Name && PushedAt.TryGetValue(key, out var value4) && Time.unscaledTime - value4 < 0.5f)
		{
			Diagnostics.Count("followeranim-contested");
			string item = slot + ":" + desired.Name;
			if (FightLogged.Add(item))
			{
				MpLog.Info($"track {slot} keeps being taken back from '{desired.Name}'; re-asserting it at most every {0.5f:0.00}s");
			}
			return;
		}
		Replaying = true;
		try
		{
			if (string.IsNullOrEmpty(desired.Name))
			{
				Pushed[key] = animationState.SetEmptyAnimation(slot, 0.1f);
			}
			else
			{
				if (follower.Spine.Skeleton?.Data?.FindAnimation(desired.Name) == null)
				{
					Diagnostics.Count("followeranim-missing");
					if (!MissingLogged.Contains(desired.Name))
					{
						MissingLogged.Add(desired.Name);
						MpLog.Info("'" + desired.Name + "' is not in this follower's skeleton; it will hold its last frame");
					}
					return;
				}
				Pushed[key] = animationState.SetAnimation(slot, desired.Name, desired.Loop);
				Diagnostics.Count("followeranim-shown");
			}
			LastPush[key] = desired.Name;
			PushedAt[key] = Time.unscaledTime;
		}
		finally
		{
			Replaying = false;
		}
	}

	private static Follower Find(int id)
	{
		foreach (Follower follower in Follower.Followers)
		{
			if (follower != null && follower.Brain?.Info != null && follower.Brain.Info.ID == id)
			{
				return follower;
			}
		}
		return null;
	}

	private static void LateTick()
	{
		if (!MpSession.IsClient || !MpSession.Connected || !InSyncedLocation)
		{
			return;
		}
		float unscaledTime = Time.unscaledTime;
		float t = 1f - Mathf.Exp(-10f * Time.unscaledDeltaTime);
		foreach (Follower follower in Follower.Followers)
		{
			if (follower == null || !follower.isActiveAndEnabled || follower.Brain?.Info == null)
			{
				continue;
			}
			int iD = follower.Brain.Info.ID;
			bool localDriving = DrivesLocalPath(follower);
			Action arrival = follower._onPathComplete;
			if (localDriving && arrival != null)
			{
				if (!PathWaitStarted.TryGetValue(iD, out var wait) || !ReferenceEquals(wait.callback, arrival))
				{
					PathWaitStarted[iD] = (arrival, unscaledTime);
				}
				else if (unscaledTime - wait.since >= PathFailsafeSeconds)
				{
					PathWaitStarted.Remove(iD);
					try
					{
						if (follower._currentPath != null && follower._currentPath.Count > 0)
						{
							Vector3 dest = follower._currentPath[follower._currentPath.Count - 1];
							follower.transform.position = new Vector3(dest.x, dest.y, follower.transform.position.z);
						}
						// ClearPath leaves the callback intact. Consume it before invoking
						// user code, which can synchronously install the next GoTo.
						follower._onPathComplete = null;
						follower.ClearPath();
						if (follower.State != null)
						{
							follower.State.CURRENT_STATE = StateMachine.State.Idle;
						}
						arrival.Invoke();
						Diagnostics.Count("followerpath-failsafe");
					}
					catch (Exception ex)
					{
						MpLog.Warn("completing stalled follower GoTo path: " + ex.Message);
					}
				}
			}
			else
			{
				PathWaitStarted.Remove(iD);
			}

			if (_lastMoveEpoch != MpSession.RoomEpoch || !Targets.TryGetValue(iD, out var value) || unscaledTime - value.At >= StaleSeconds)
			{
				continue;
			}
			if (!localDriving)
			{
				Vector3 position = follower.transform.position;
				Vector3 vector = new Vector3(value.Position.x, value.Position.y, position.z);
				follower.transform.position = (((vector - position).sqrMagnitude > 16f) ? vector : Vector3.Lerp(position, vector, t));
				if (follower.State != null)
				{
					follower.State.facingAngle = value.Facing;
				}
				if (follower.Spine?.skeleton != null)
				{
					follower.Spine.skeleton.ScaleX = (value.Facing > 90f && value.Facing < 270f) ? 1f : -1f;
				}
				for (int i = 0; i < 2; i++)
				{
					if (Wanted.TryGetValue(iD * 2 + i, out var value2))
					{
						Apply(follower, i, value2);
					}
				}
			}
		}
	}
}
