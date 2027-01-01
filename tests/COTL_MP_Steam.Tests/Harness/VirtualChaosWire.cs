namespace COTL_MP_Steam.Tests.Harness;

public interface ITestTransport
{
    ulong LocalPeerId { get; }
    bool Connected { get; }
    int MaxMessagesPerPump { get; set; }
    event Action<ulong, byte[]>? OnMessage;
    void Send(ulong targetPeerId, ReadOnlySpan<byte> payload, bool reliable, bool bulk = false);
    int Pump();
    long PendingReliableBytes(int? lane = null);
}

public sealed class WireStats
{
    public long SentPackets { get; internal set; }
    public long DeliveredPackets { get; internal set; }
    public long DroppedUnreliable { get; internal set; }
    public long ReliableRetransmits { get; internal set; }
    public long ReorderedPackets { get; internal set; }
    public long DuplicatedPackets { get; internal set; }
    public long BytesSent { get; internal set; }
    public long BytesDelivered { get; internal set; }
    public int PeakReadyQueueDepth { get; internal set; }
}

/// <summary>
/// Deterministic two-peer chaos wire simulating Valve SteamNetworkingSockets 2-lane semantics:
/// - Lane 0 (Gameplay): unreliable (loss/reorder/dup) + reliable ordered stream.
/// - Lane 1 (Bulk): independent reliable ordered stream (does NOT head-of-line block Lane 0).
/// All randomness is driven exclusively by the explicit seed; all timing by VirtualClock.
/// </summary>
public sealed class VirtualChaosWire
{
    public const ulong HostPeerId = 76561198000000001UL;
    public const ulong GuestPeerId = 76561198000000002UL;
    public const int GameplayLane = 0;
    public const int BulkLane = 1;
    public const int MaxMessageBytes = 524288;

    private readonly VirtualClock _clock;
    private readonly Random _rng;
    private ChaosProfile _profile;
    private double _partitionUntilSeconds = -1.0;

    public WireEndpoint Host { get; }
    public WireEndpoint Guest { get; }
    public WireStats Stats { get; } = new();
    public ChaosProfile Profile => _profile;

    public VirtualChaosWire(VirtualClock clock, ChaosProfile profile, int seed = 1337)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _rng = new Random(seed);
        Host = new WireEndpoint(this, HostPeerId, GuestPeerId);
        Guest = new WireEndpoint(this, GuestPeerId, HostPeerId);
    }

    public void SetProfile(ChaosProfile profile) =>
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));

    public void SimulatePartition(double durationSeconds)
    {
        if (durationSeconds <= 0.0) return;
        _partitionUntilSeconds = Math.Max(_partitionUntilSeconds, _clock.NowSeconds + durationSeconds);
    }

    /// <summary>
    /// Injects a burst of raw frames directly onto the wire (useful for simulating
    /// stale pre-transition snapshots arriving after a room change or receive bursts > 32).
    /// </summary>
    public void InjectBurst(bool fromHost, IEnumerable<byte[]> payloads, bool reliable, bool bulk = false, double extraDelayMs = 0.0)
    {
        var sender = fromHost ? Host : Guest;
        var receiver = fromHost ? Guest : Host;
        foreach (var payload in payloads)
        {
            Transmit(sender, receiver, payload, reliable, bulk, extraDelayMs);
        }
    }

    /// <summary>Advances the clock by dt and pumps both endpoints.</summary>
    public (int hostDrained, int guestDrained) Step(double deltaSeconds)
    {
        _clock.Advance(deltaSeconds);
        return (Host.Pump(), Guest.Pump());
    }

    /// <summary>Steps at fixed 60 Hz until both endpoints are quiescent or maxSeconds elapses.</summary>
    public int DrainUntilQuiet(double maxSeconds = 10.0, double stepSeconds = 1.0 / 60.0)
    {
        int total = 0;
        double deadline = _clock.NowSeconds + maxSeconds;
        while (_clock.NowSeconds < deadline)
        {
            var (h, g) = Step(stepSeconds);
            total += h + g;
            if (!Host.HasPendingWork && !Guest.HasPendingWork && _clock.NowSeconds >= _partitionUntilSeconds)
                break;
        }
        return total;
    }

    internal void Transmit(WireEndpoint sender, WireEndpoint receiver, ReadOnlySpan<byte> payload, bool reliable, bool bulk, double forcedExtraDelayMs = 0.0)
    {
        if (payload.Length > MaxMessageBytes)
            throw new InvalidOperationException($"Payload {payload.Length} exceeds MaxMessageBytes ({MaxMessageBytes}).");

        byte[] copy = payload.ToArray();
        int lane = (reliable && bulk) ? BulkLane : GameplayLane;
        double now = _clock.NowSeconds;

        Stats.SentPackets++;
        Stats.BytesSent += copy.Length;

        double serializationDelaySec = sender.ReserveBandwidth(now, copy.Length, _profile.RateLimitKBPerSec);
        double baseDelaySec = ComputeOneWayDelaySeconds() + serializationDelaySec + (forcedExtraDelayMs / 1000.0);

        if (!reliable)
        {
            if (IsPartitioned(now) || RollPercent(_profile.LossPercent))
            {
                Stats.DroppedUnreliable++;
                return;
            }

            double deliverAt = now + baseDelaySec;
            if (RollPercent(_profile.ReorderPercent))
            {
                double extra = (_profile.ReorderExtraDelayMs * (0.5 + 0.5 * _rng.NextDouble())) / 1000.0;
                deliverAt += extra;
                Stats.ReorderedPackets++;
            }

            receiver.EnqueueInFlight(new InFlightPacket(
                SenderId: sender.LocalPeerId,
                Payload: copy,
                Reliable: false,
                Lane: GameplayLane,
                ReliableSeq: 0,
                ArriveAtSeconds: deliverAt));

            if (RollPercent(_profile.DuplicatePercent))
            {
                double dupExtra = (_profile.DuplicateMaxDelayMs * _rng.NextDouble()) / 1000.0;
                Stats.DuplicatedPackets++;
                receiver.EnqueueInFlight(new InFlightPacket(
                    SenderId: sender.LocalPeerId,
                    Payload: (byte[])copy.Clone(),
                    Reliable: false,
                    Lane: GameplayLane,
                    ReliableSeq: 0,
                    ArriveAtSeconds: deliverAt + dupExtra));
            }
            return;
        }

        // Reliable lane (ordered per-lane; simulated packet loss causes realistic retransmit delay).
        long seq = sender.NextReliableSeq(lane);
        double relDeliverAt = now + baseDelaySec;
        if (IsPartitioned(now))
        {
            relDeliverAt = Math.Max(relDeliverAt, _partitionUntilSeconds + ComputeOneWayDelaySeconds());
            Stats.ReliableRetransmits++;
        }

        double rttSec = Math.Max(0.02, (2.0 * _profile.OneWayDelayMs) / 1000.0);
        int retransmits = 0;
        while (RollPercent(_profile.LossPercent) && retransmits < 8)
        {
            retransmits++;
            Stats.ReliableRetransmits++;
            relDeliverAt += rttSec * _profile.RetransmitRttFactor * (0.85 + 0.3 * _rng.NextDouble());
        }

        sender.TrackReliablePending(lane, copy.Length, relDeliverAt);
        receiver.EnqueueInFlight(new InFlightPacket(
            SenderId: sender.LocalPeerId,
            Payload: copy,
            Reliable: true,
            Lane: lane,
            ReliableSeq: seq,
            ArriveAtSeconds: relDeliverAt));
    }

    internal double NowSeconds => _clock.NowSeconds;

    private bool IsPartitioned(double now) => _partitionUntilSeconds > 0.0 && now < _partitionUntilSeconds;

    private bool RollPercent(double percent) => percent > 0.0 && (_rng.NextDouble() * 100.0) < percent;

    private double ComputeOneWayDelaySeconds()
    {
        double jitter = (_rng.NextDouble() * 2.0 - 1.0) * _profile.JitterMs;
        double ms = Math.Max(0.5, _profile.OneWayDelayMs + jitter);
        return ms / 1000.0;
    }

    internal readonly record struct InFlightPacket(
        ulong SenderId,
        byte[] Payload,
        bool Reliable,
        int Lane,
        long ReliableSeq,
        double ArriveAtSeconds);

    public sealed class WireEndpoint : ITestTransport
    {
        private readonly VirtualChaosWire _wire;
        private readonly ulong _remotePeerId;
        private readonly List<InFlightPacket> _inFlight = new();
        private readonly Dictionary<long, InFlightPacket>[] _reorderHold =
        {
            new(), // GameplayLane
            new(), // BulkLane
        };
        private readonly long[] _nextSendSeq = { 1, 1 };
        private readonly long[] _expectedRecvSeq = { 1, 1 };
        private readonly Queue<(ulong sender, byte[] payload)> _readyQueue = new();
        private readonly List<(int lane, int bytes, double ackAt)> _pendingReliable = new();
        private double _nextSendSlotSeconds;

        public ulong LocalPeerId { get; }
        public bool Connected { get; set; } = true;
        /// <summary>
        /// Maximum messages delivered per Pump() call.
        /// Set to 32 to replicate legacy SteamTransport.Receive single-call cap; 512+ for drained loop.
        /// </summary>
        public int MaxMessagesPerPump { get; set; } = 512;

        public int ReadyQueueDepth => _readyQueue.Count;
        public bool HasPendingWork =>
            _inFlight.Count > 0 ||
            _readyQueue.Count > 0 ||
            _reorderHold[0].Count > 0 ||
            _reorderHold[1].Count > 0;

        public event Action<ulong, byte[]>? OnMessage;

        internal WireEndpoint(VirtualChaosWire wire, ulong localPeerId, ulong remotePeerId)
        {
            _wire = wire;
            LocalPeerId = localPeerId;
            _remotePeerId = remotePeerId;
        }

        public void Send(ulong targetPeerId, ReadOnlySpan<byte> payload, bool reliable, bool bulk = false)
        {
            if (!Connected) return;
            if (targetPeerId != _remotePeerId)
                throw new ArgumentException($"Unknown target peer {targetPeerId} (expected {_remotePeerId}).");
            var receiver = ReferenceEquals(this, _wire.Host) ? _wire.Guest : _wire.Host;
            _wire.Transmit(this, receiver, payload, reliable, bulk);
        }

        public int Pump()
        {
            if (!Connected) return 0;

            double now = _wire.NowSeconds;
            PruneAckedReliable(now);

            // Move arrived packets from wire to ready/reorder buffers, ordered by arrival timestamp.
            List<InFlightPacket>? arrived = null;
            for (int i = _inFlight.Count - 1; i >= 0; i--)
            {
                if (_inFlight[i].ArriveAtSeconds <= now)
                {
                    arrived ??= new List<InFlightPacket>();
                    arrived.Add(_inFlight[i]);
                    _inFlight.RemoveAt(i);
                }
            }

            if (arrived != null)
            {
                arrived.Sort((a, b) => a.ArriveAtSeconds.CompareTo(b.ArriveAtSeconds));
                foreach (var pkt in arrived)
                {
                    if (!pkt.Reliable)
                    {
                        _readyQueue.Enqueue((pkt.SenderId, pkt.Payload));
                        continue;
                    }

                    // Strict per-lane reliable ordering (head-of-line holds out-of-order reliable packets on same lane).
                    var hold = _reorderHold[pkt.Lane];
                    hold[pkt.ReliableSeq] = pkt;
                    while (hold.Remove(_expectedRecvSeq[pkt.Lane], out var nextInOrder))
                    {
                        _expectedRecvSeq[pkt.Lane]++;
                        _readyQueue.Enqueue((nextInOrder.SenderId, nextInOrder.Payload));
                    }
                }
            }

            if (_readyQueue.Count > _wire.Stats.PeakReadyQueueDepth)
                _wire.Stats.PeakReadyQueueDepth = _readyQueue.Count;

            int delivered = 0;
            int budget = COTL_MP_Steam.Core.Sync.SyncMutants.CapReceivePumpAt32
                ? 32
                : Math.Max(1, MaxMessagesPerPump);
            while (delivered < budget && _readyQueue.Count > 0 && Connected)
            {
                var (sender, payload) = _readyQueue.Dequeue();
                delivered++;
                _wire.Stats.DeliveredPackets++;
                _wire.Stats.BytesDelivered += payload.Length;
                OnMessage?.Invoke(sender, payload);
            }
            return delivered;
        }

        public long PendingReliableBytes(int? lane = null)
        {
            PruneAckedReliable(_wire.NowSeconds);
            long total = 0;
            foreach (var entry in _pendingReliable)
            {
                if (!lane.HasValue || entry.lane == lane.Value)
                    total += entry.bytes;
            }
            return total;
        }

        internal long NextReliableSeq(int lane) => _nextSendSeq[lane]++;

        internal double ReserveBandwidth(double now, int byteLength, int rateLimitKBPerSec)
        {
            if (rateLimitKBPerSec <= 0) return 0.0;
            double start = Math.Max(now, _nextSendSlotSeconds);
            double txSec = byteLength / (rateLimitKBPerSec * 1024.0);
            _nextSendSlotSeconds = start + txSec;
            return _nextSendSlotSeconds - now;
        }

        internal void TrackReliablePending(int lane, int bytes, double deliverAt) =>
            _pendingReliable.Add((lane, bytes, deliverAt));

        internal void EnqueueInFlight(InFlightPacket pkt) => _inFlight.Add(pkt);

        private void PruneAckedReliable(double now)
        {
            for (int i = _pendingReliable.Count - 1; i >= 0; i--)
            {
                if (_pendingReliable[i].ackAt <= now)
                    _pendingReliable.RemoveAt(i);
            }
        }
    }
}
