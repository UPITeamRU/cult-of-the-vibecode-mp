using System;
using COTL_MP_Steam.Core.Math;

namespace COTL_MP_Steam.Core.Sync;

public readonly struct SnapshotSample
{
    public readonly uint Seq;
    public readonly uint RoomEpoch;
    public readonly double SenderTime;
    public readonly NetVec3 Position;
    public readonly NetVec2 Velocity;
    public readonly float Facing;
    public readonly float Look;
    public readonly byte State;
    public readonly bool HasExplicitVelocity;

    public SnapshotSample(
        uint seq,
        uint roomEpoch,
        double senderTime,
        NetVec3 position,
        NetVec2 velocity,
        float facing,
        float look,
        byte state,
        bool hasExplicitVelocity = false)
    {
        Seq = seq;
        RoomEpoch = roomEpoch;
        SenderTime = senderTime;
        Position = position;
        Velocity = velocity;
        Facing = facing;
        Look = look;
        State = state;
        HasExplicitVelocity = hasExplicitVelocity;
    }
}

/// <summary>
/// Sequenced, roomEpoch-gated, anti-jitter snapshot smoother for remote players and enemies.
/// Eliminates raw wall-clock finite-difference velocity explosions, out-of-order oscillation,
/// and cross-room stale-snapshot teleports.
/// </summary>
public sealed class SnapshotSmoother
{
    private readonly float _snapDistanceSq;
    private readonly float _followSharpness;
    private readonly float _maxLeadSeconds;
    private readonly float _maxSpeed;
    private readonly float _stopDeadband;
    private readonly float _velocityEmaAlpha;
    private readonly float _minSampleDt;

    private bool _hasSample;
    private uint _activeEpoch;
    private uint _lastSeq;
    private double _lastSenderTime;
    private double _targetReceivedAt;
    private NetVec3 _currentPosition;
    private NetVec3 _targetPosition;
    private NetVec2 _velocity;
    private float _lastFacing;
    private float _lastLook;
    private byte _lastState;

    public uint ActiveEpoch => _activeEpoch;
    public bool HasTarget => _hasSample;
    public uint LastSeq => _lastSeq;
    public NetVec3 CurrentPosition => _currentPosition;
    public NetVec3 TargetPosition => _targetPosition;
    public NetVec2 SmoothedVelocity => _velocity;
    public float LastFacing => _lastFacing;
    public float LastLook => _lastLook;
    public byte LastState => _lastState;

    public int DroppedStaleEpochCount { get; private set; }
    public int DroppedOutOfOrderCount { get; private set; }
    public int SnapCount { get; private set; }

    public SnapshotSmoother(
        float snapDistance = 6f,
        float followSharpness = 16f,
        float maxLeadSeconds = 0.06f,
        float maxSpeed = 18f,
        float stopDeadband = 0.02f,
        float velocityEmaAlpha = 0.35f,
        float minSampleDt = 0.008f)
    {
        _snapDistanceSq = snapDistance * snapDistance;
        _followSharpness = followSharpness;
        _maxLeadSeconds = maxLeadSeconds;
        _maxSpeed = maxSpeed;
        _stopDeadband = stopDeadband;
        _velocityEmaAlpha = velocityEmaAlpha;
        _minSampleDt = minSampleDt;
    }

    public static bool IsNewerSeq(uint incoming, uint last) => unchecked((int)(incoming - last)) > 0;

    public void ResetForRoom(uint roomEpoch, NetVec3 initialPosition)
    {
        _activeEpoch = roomEpoch;
        _hasSample = false;
        _lastSeq = 0;
        _lastSenderTime = 0;
        _targetReceivedAt = 0;
        _currentPosition = initialPosition;
        _targetPosition = initialPosition;
        _velocity = NetVec2.Zero;
    }

    // A scripted local walk can temporarily own the transform. Preserve the latest wire target.
    public void ObserveScriptedPosition(NetVec3 position) => _currentPosition = position;

    // Interior and base colliders describe buildable ground or just one island.
    // A confirmed player can be on a bridge, pier or outside the build grid.
    // Keep exact owner coordinates there. Never discard dungeon room boundaries.
    public static RoomBounds2D PuppetBounds(RoomBounds2D floor, NetVec3 owner, bool dungeon)
    {
        if (dungeon || floor == null || !floor.IsValid || floor.Contains(owner, 0.2f))
            return floor;
        return null;
    }

    public bool Apply(SnapshotSample sample, double localNow, RoomBounds2D bounds = null)
    {
        if (float.IsNaN(sample.Position.X) || float.IsNaN(sample.Position.Y) || float.IsNaN(sample.Position.Z) ||
            float.IsInfinity(sample.Position.X) || float.IsInfinity(sample.Position.Y) || float.IsInfinity(sample.Position.Z))
        {
            return false;
        }

        if (!SyncMutants.DisableSnapshotSeqAndEpoch)
        {
            if (_activeEpoch != 0 && sample.RoomEpoch != _activeEpoch)
            {
                DroppedStaleEpochCount++;
                return false;
            }
            if (_hasSample && !IsNewerSeq(sample.Seq, _lastSeq))
            {
                DroppedOutOfOrderCount++;
                return false;
            }
        }

        NetVec3 pos = sample.Position;
        if (bounds != null && bounds.IsValid && !SyncMutants.DisableSnapshotSeqAndEpoch)
        {
            pos = bounds.ClampInside(pos, 0.2f);
        }

        if (SyncMutants.UseRawUnclampedExtrapolation)
        {
            // Mutant reproducing legacy v0.1.0 PlayerPuppet.Apply raw wall-clock finite-difference velocity.
            if (_hasSample && localNow > _targetReceivedAt)
            {
                float rawDt = (float)(localNow - _targetReceivedAt);
                NetVec2 rawVel = (pos.XY - _targetPosition.XY) / rawDt;
                _velocity = rawVel.SqrMagnitude > 400f ? NetVec2.Zero : rawVel;
            }
            if (!_hasSample || NetVec3.SqrDistance(pos, _currentPosition) > _snapDistanceSq)
            {
                _currentPosition = pos;
                _velocity = NetVec2.Zero;
                SnapCount++;
            }
            _targetPosition = pos;
            _targetReceivedAt = localNow;
            _lastSeq = sample.Seq;
            _lastSenderTime = sample.SenderTime;
            _lastFacing = sample.Facing;
            _lastLook = sample.Look;
            _lastState = sample.State;
            _hasSample = true;
            return true;
        }

        bool snapped = false;
        if (!_hasSample || NetVec3.SqrDistance(pos, _currentPosition) > _snapDistanceSq)
        {
            _currentPosition = pos;
            _velocity = NetVec2.Zero;
            snapped = true;
            SnapCount++;
        }
        else
        {
            NetVec2 disp = pos.XY - _targetPosition.XY;
            float dist = disp.Magnitude;
            if (dist < _stopDeadband)
            {
                _velocity = NetVec2.Zero;
            }
            else
            {
                double dt = sample.SenderTime > _lastSenderTime
                    ? sample.SenderTime - _lastSenderTime
                    : localNow - _targetReceivedAt;
                dt = System.Math.Max(_minSampleDt, System.Math.Min(dt, 0.5));
                NetVec2 instVel = sample.HasExplicitVelocity ? sample.Velocity : disp / (float)dt;
                if (!float.IsFinite(instVel.SqrMagnitude) || instVel.Magnitude > _maxSpeed * 1.5f ||
                    NetVec2.Dot(instVel, disp) < 0f)
                {
                    _velocity = NetVec2.Zero;
                    instVel = NetVec2.Zero;
                }
                instVel = ClampSpeed(instVel, _maxSpeed);

                // If direction sharply reversed against prior velocity while displacement is tiny, dampen aggressively.
                if (_velocity.SqrMagnitude > 0.01f && NetVec2.Dot(instVel, _velocity) < 0f && dist < 0.15f)
                {
                    _velocity = NetVec2.Zero;
                }
                else
                {
                    _velocity = NetVec2.Lerp(_velocity, instVel, _velocityEmaAlpha);
                }
            }
        }

        if (_activeEpoch == 0 && sample.RoomEpoch != 0)
        {
            _activeEpoch = sample.RoomEpoch;
        }

        _targetPosition = pos;
        _targetReceivedAt = localNow;
        _lastSeq = sample.Seq;
        _lastSenderTime = sample.SenderTime;
        _lastFacing = sample.Facing;
        _lastLook = sample.Look;
        _lastState = sample.State;
        _hasSample = true;

        if (snapped && sample.HasExplicitVelocity && sample.Velocity.SqrMagnitude <= _maxSpeed * _maxSpeed)
        {
            _velocity = ClampSpeed(sample.Velocity, _maxSpeed);
        }

        return true;
    }

    public NetVec3 Step(double localNow, float dt, RoomBounds2D bounds = null, float transitSeconds = 0f)
    {
        if (!_hasSample)
            return _currentPosition;

        if (dt < 0f) dt = 0f;
        if (dt > 0.1f) dt = 0.1f;

        if (SyncMutants.UseRawUnclampedExtrapolation)
        {
            float lead = (float)System.Math.Min(System.Math.Max(0.0, localNow - _targetReceivedAt), 0.12);
            NetVec3 aim = new NetVec3(
                _targetPosition.X + _velocity.X * lead,
                _targetPosition.Y + _velocity.Y * lead,
                _targetPosition.Z);
            float tRaw = 1f - MathF.Exp(-20f * dt);
            _currentPosition = NetVec3.Lerp(_currentPosition, aim, tRaw);
            return _currentPosition;
        }

        double age = localNow - _targetReceivedAt;
        if (age < 0.0) age = 0.0;

        // Bounded damped lead: decays velocity influence smoothly so packets stopping/dropping never overshoot.
        NetVec2 leadOffset = NetVec2.Zero;
        if (_maxLeadSeconds > 0f && _velocity.SqrMagnitude > 0.0025f)
        {
            float clampedAge = (float)System.Math.Min(age, _maxLeadSeconds);
            // Fade lead back to zero at the horizon, including when a stop packet was lost.
            float damp = 1f - clampedAge / _maxLeadSeconds;
            // Receipt time excludes transport latency. Compensate it only while fresh
            // samples keep arriving, never keep drifting after a lost stop packet.
            float transit = float.IsFinite(transitSeconds) ? MathF.Min(_maxLeadSeconds, MathF.Max(0f, transitSeconds)) : 0f;
            leadOffset = _velocity * ((clampedAge + transit) * damp);
            // Never lead further than 0.75 units ahead of last confirmed target.
            float leadMag = leadOffset.Magnitude;
            if (leadMag > 0.75f)
                leadOffset = leadOffset * (0.75f / leadMag);
        }

        // Decay residual velocity if no fresh packet arrived recently.
        if (age > _maxLeadSeconds)
        {
            float decay = MathF.Exp(-12f * dt);
            _velocity = _velocity * decay;
            if (_velocity.SqrMagnitude < 0.001f)
                _velocity = NetVec2.Zero;
        }

        NetVec3 desired = new NetVec3(
            _targetPosition.X + leadOffset.X,
            _targetPosition.Y + leadOffset.Y,
            _targetPosition.Z);

        if (bounds != null && bounds.IsValid)
            desired = bounds.ClampInside(desired, 0.2f);

        float distToTarget = NetVec3.Distance2D(_currentPosition, _targetPosition);
        if (distToTarget < _stopDeadband && _velocity.SqrMagnitude < 0.01f)
        {
            _currentPosition = _targetPosition;
            return _currentPosition;
        }

        float t = 1f - MathF.Exp(-_followSharpness * dt);
        _currentPosition = NetVec3.Lerp(_currentPosition, desired, t);

        if (bounds != null && bounds.IsValid)
            _currentPosition = bounds.ClampInside(_currentPosition, 0.2f);

        return _currentPosition;
    }

    private static NetVec2 ClampSpeed(NetVec2 vel, float maxSpeed)
    {
        float sq = vel.SqrMagnitude;
        float maxSq = maxSpeed * maxSpeed;
        if (sq <= maxSq) return vel;
        float m = MathF.Sqrt(sq);
        return m > 1e-6f ? vel * (maxSpeed / m) : NetVec2.Zero;
    }
}
