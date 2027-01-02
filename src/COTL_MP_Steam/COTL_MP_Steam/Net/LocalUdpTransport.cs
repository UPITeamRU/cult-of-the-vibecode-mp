using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using COTL_MP_Steam.Core.Sync;
using Steamworks;
using UnityEngine;

namespace COTL_MP_Steam.Net;

/// <summary>
/// Dev-only loopback UDP transport for 1-PC multi-instance sandbox testing (active ONLY when
/// `--mp-transport=local` is passed on the command line). Implements two independent reliable
/// ordered lanes (gameplay Lane 0 + bulk Lane 1) with automatic UDP fragmentation (so 192 KB
/// SaveHandoff chunks transfer cleanly), per-packet ACKs/retransmit, and unreliable datagrams.
/// </summary>
internal sealed class LocalUdpTransport : ITransport
{
	public const ulong HostSteamId = 76561198000000001UL;
	public const ulong GuestSteamId = 76561198000000002UL;

	private const byte FlagReliable = 0x01;
	private const byte FlagBulk = 0x02;
	private const byte FlagAck = 0x04;
	private const byte FlagConnect = 0x08;
	private const byte FlagConnectAck = 0x10;
	private const byte FlagClose = 0x20;
	private const int HeaderBytes = 10;
	private const int MaxChunkPayload = 1150;
	private const int MaxMessagesPerPump = 512;
	private const float RetransmitInterval = 0.08f;
	private const float ConnectRetryInterval = 0.25f;

	private sealed class SentPacket
	{
		public uint Seq;
		public byte[] Frame;
		public float SentAt;
		public float LastRetryAt;
		public int PayloadBytes;
	}

	private sealed class FragmentBucket
	{
		public byte[][] Parts;
		public int Received;
		public int TotalBytes;
		public float CreatedAt;
	}

	private sealed class LaneState
	{
		public uint NextSendSeq = 1;
		public uint ExpectedRecvSeq = 1;
		public readonly SortedDictionary<uint, SentPacket> InFlight = new SortedDictionary<uint, SentPacket>();
		public readonly SortedDictionary<uint, byte[]> OutOfOrder = new SortedDictionary<uint, byte[]>();
		public readonly Dictionary<uint, FragmentBucket> Fragments = new Dictionary<uint, FragmentBucket>();
		public long PendingBytes;

	}

	public static bool IsEnabled { get; private set; }
	public static string ConfiguredRole { get; private set; }
	public static IPEndPoint ConfiguredBind { get; private set; }
	public static IPEndPoint ConfiguredPeer { get; private set; }

	static LocalUdpTransport()
	{
		ParseCommandLine();
	}

	private static void ParseCommandLine()
	{
		try
		{
			string[] args = Environment.GetCommandLineArgs();
			string transport = null;
			string role = null;
			string bindStr = null;
			string peerStr = null;

			for (int i = 0; i < args.Length; i++)
			{
				string a = args[i] ?? string.Empty;
				if (a.StartsWith("--mp-transport=", StringComparison.OrdinalIgnoreCase))
					transport = a.Substring("--mp-transport=".Length).Trim();
				else if (a.Equals("--mp-transport", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
					transport = args[++i].Trim();
				else if (a.StartsWith("--mp-role=", StringComparison.OrdinalIgnoreCase))
					role = a.Substring("--mp-role=".Length).Trim().ToLowerInvariant();
				else if (a.Equals("--mp-role", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
					role = args[++i].Trim().ToLowerInvariant();
				else if (a.StartsWith("--mp-bind=", StringComparison.OrdinalIgnoreCase))
					bindStr = a.Substring("--mp-bind=".Length).Trim();
				else if (a.Equals("--mp-bind", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
					bindStr = args[++i].Trim();
				else if (a.StartsWith("--mp-peer=", StringComparison.OrdinalIgnoreCase))
					peerStr = a.Substring("--mp-peer=".Length).Trim();
				else if (a.Equals("--mp-peer", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
					peerStr = args[++i].Trim();
			}

			if (!string.Equals(transport, "local", StringComparison.OrdinalIgnoreCase))
				return;

			IsEnabled = true;
			ConfiguredRole = string.IsNullOrEmpty(role) ? "host" : role;
			int defaultBind = ConfiguredRole == "guest" ? 27771 : 27770;
			int defaultPeer = ConfiguredRole == "guest" ? 27770 : 27771;
			ConfiguredBind = ParseLoopbackEndpoint(bindStr, defaultBind);
			ConfiguredPeer = ParseLoopbackEndpoint(peerStr, defaultPeer);
		}
		catch (Exception ex)
		{
			MpLog.Warn("parsing local transport args: " + ex.Message);
		}
	}

	private static IPEndPoint ParseLoopbackEndpoint(string spec, int defaultPort)
	{
		if (string.IsNullOrWhiteSpace(spec))
			return new IPEndPoint(IPAddress.Loopback, defaultPort);
		int colon = spec.LastIndexOf(':');
		if (colon > 0 && int.TryParse(spec.Substring(colon + 1), out int port) && port > 0 && port <= 65535)
		{
			string hostPart = spec.Substring(0, colon);
			if (IPAddress.TryParse(hostPart, out IPAddress ip) && IPAddress.IsLoopback(ip))
				return new IPEndPoint(ip, port);
			return new IPEndPoint(IPAddress.Loopback, port);
		}
		if (int.TryParse(spec, out int onlyPort) && onlyPort > 0 && onlyPort <= 65535)
			return new IPEndPoint(IPAddress.Loopback, onlyPort);
		return new IPEndPoint(IPAddress.Loopback, defaultPort);
	}

	public static ulong LocalSyntheticSteamId => ConfiguredRole == "guest" ? GuestSteamId : HostSteamId;
	public static string LocalSyntheticName => ConfiguredRole == "guest" ? "LocalGuest" : "LocalHost";

	private UdpClient _udp;
	private sealed class Link
	{
		internal readonly CSteamID Id;
		internal readonly IPEndPoint Endpoint;
		internal readonly LaneState[] Lanes = { new LaneState(), new LaneState() };
		internal float RttMs = 10f;
		internal uint NextUnreliableSeq = 1;
		internal long Pending => Lanes[0].PendingBytes + Lanes[1].PendingBytes;

		internal Link(ulong id, IPEndPoint endpoint)
		{
			Id = new CSteamID(id);
			Endpoint = endpoint;
		}
	}

	private readonly Dictionary<ulong, Link> _links = new();
	private Link _connecting;
	private bool _listening;
	private float _nextConnectPing;

	public bool IsLocalLoopback => true;
	public int MaxLinks { get; set; } = 1;
	public bool Listening => _listening;
	public bool HasConnection => _connecting != null || Connected;
	public bool Connected => _links.Count != 0;

	public event Action<ulong> OnConnected;
	public event Action<ulong, string> OnDisconnected;
	public event Action<ulong, byte[], int, int> OnMessage;
	public event Action<CSteamID> OnPeerConnected;
	public event Action<CSteamID, string> OnPeerDisconnected;
	public event Action<CSteamID, NetReader> OnPeerMessage;

	private void EnsureSocket()
	{
		if (_udp != null) return;
		IPEndPoint bind = ConfiguredBind ?? new IPEndPoint(IPAddress.Loopback, 27770);
		_udp = new UdpClient(bind);
		_udp.Client.ReceiveBufferSize = 4 * 1024 * 1024;
		_udp.Client.SendBufferSize = 4 * 1024 * 1024;
		_udp.Client.Blocking = false;
		// Disable Windows SIO_UDP_CONNRESET ICMP port-unreachable exceptions on loopback.
		try
		{
			const int SIO_UDP_CONNRESET = -1744830452;
			_udp.Client.IOControl((IOControlCode)SIO_UDP_CONNRESET, new byte[4], null);
		}
		catch
		{
		}
		MpLog.Info($"[LocalUdp] bound loopback UDP socket on {bind}");
	}

	public void Listen()
	{
		EnsureSocket();
		_listening = true;
		MpLog.Info($"[LocalUdp] listening on {ConfiguredBind} for up to {MaxLinks} guests");
	}

	public void Connect(CSteamID host)
	{
		Connect(host.m_SteamID);
	}

	public void Connect(ulong hostPeerId)
	{
		EnsureSocket();
		_listening = false;
		_connecting = new Link(hostPeerId != 0 ? hostPeerId : HostSteamId,
			ConfiguredPeer ?? new IPEndPoint(IPAddress.Loopback, 27770));
		_nextConnectPing = 0f;
		MpLog.Info($"[LocalUdp] connecting from {ConfiguredBind} to {_connecting.Endpoint}");
	}

	public bool IsConnected(CSteamID remote) => IsConnected(remote.m_SteamID);
	public bool IsConnected(ulong peerId) => _links.ContainsKey(peerId);

	public void ApplySendRate()
	{
	}

	public void Send(CSteamID target, NetWriter writer, bool reliable, bool bulk)
	{
		Send(target.m_SteamID, writer.Buffer, 0, writer.Length, reliable, bulk);
	}

	public void Send(ulong peerId, byte[] buffer, int offset, int length, bool reliable, bool bulk = false)
	{
		if (_udp == null || !_links.TryGetValue(peerId, out Link link))
			return;
		if (length <= 0 || length > Protocol.MaxMessageBytes)
			return;

		int laneIdx = (reliable && bulk) ? 1 : 0;
		byte baseFlags = (byte)((reliable ? FlagReliable : 0) | (laneIdx == 1 ? FlagBulk : 0));

		if (!reliable)
		{
			if (length > MaxChunkPayload)
				return;
			uint seq = link.NextUnreliableSeq++;
			byte[] frame = BuildFrame(baseFlags, (byte)laneIdx, seq, 0, 1, buffer, offset, length);
			SendRaw(frame, link.Endpoint);
			return;
		}

		LaneState lane = link.Lanes[laneIdx];
		int fragCount = (length + MaxChunkPayload - 1) / MaxChunkPayload;
		if (fragCount > ushort.MaxValue)
		{
			MpLog.Error($"[LocalUdp] message too large to fragment ({length} bytes)");
			return;
		}

		float now = Time.realtimeSinceStartup;
		uint msgFirstSeq = lane.NextSendSeq;
		for (int i = 0; i < fragCount; i++)
		{
			int chunkOffset = offset + i * MaxChunkPayload;
			int chunkLen = Math.Min(MaxChunkPayload, length - i * MaxChunkPayload);
			uint seq = lane.NextSendSeq++;
			byte[] frame = BuildFrame(baseFlags, (byte)laneIdx, seq, (ushort)i, (ushort)fragCount, buffer, chunkOffset, chunkLen);
			var sent = new SentPacket
			{
				Seq = seq,
				Frame = frame,
				SentAt = now,
				LastRetryAt = now,
				PayloadBytes = chunkLen
			};
			lane.InFlight[seq] = sent;
			lane.PendingBytes += chunkLen;
			SendRaw(frame, link.Endpoint);
		}
		_ = msgFirstSeq;
	}

	public void Pump()
	{
		if (_udp == null)
			return;

		float now = Time.realtimeSinceStartup;
		if (_connecting != null && now >= _nextConnectPing)
		{
			_nextConnectPing = now + ConnectRetryInterval;
			SendControl(FlagConnect, 0, 0, _connecting.Endpoint);
		}

		// Retransmit unacked reliable frames on both lanes.
		foreach (Link link in _links.Values)
		foreach (LaneState lane in link.Lanes)
		{
			if (lane.InFlight.Count == 0) continue;
			foreach (SentPacket pkt in lane.InFlight.Values)
			{
				if (now - pkt.LastRetryAt >= RetransmitInterval)
				{
					pkt.LastRetryAt = now;
					SendRaw(pkt.Frame, link.Endpoint);
				}
			}
		}

		int budget = SyncMutants.CapReceivePumpAt32 ? 32 : MaxMessagesPerPump;
		int processed = 0;
		IPEndPoint sender = new IPEndPoint(IPAddress.Any, 0);

		while (processed < budget && _udp != null && _udp.Available > 0)
		{
			byte[] data;
			try
			{
				data = _udp.Receive(ref sender);
			}
			catch (SocketException)
			{
				break;
			}
			catch (ObjectDisposedException)
			{
				break;
			}

			if (data == null || data.Length < HeaderBytes)
				continue;

			processed++;
			HandleFrame(data, sender, now);
		}
	}

	private void HandleFrame(byte[] data, IPEndPoint sender, float now)
	{
		byte flags = data[0];
		byte laneIdx = data[1];
		uint seq = ReadUInt32(data, 2);
		ushort fragIndex = ReadUInt16(data, 6);
		ushort fragCount = ReadUInt16(data, 8);

		// Each loopback endpoint has independent sequence numbers, ACKs and fragments.
		Link link = null;
		foreach (Link candidate in _links.Values)
		{
			if (candidate.Endpoint.Equals(sender)) { link = candidate; break; }
		}
		if ((flags & FlagConnect) != 0)
		{
			if (!_listening || !IPAddress.IsLoopback(sender.Address)) return;
			if (link != null)
			{
				SendControl(FlagConnectAck, 0, 0, sender);
				return;
			}
			if (_links.Count >= MaxLinks) return;
			ulong id = GuestSteamId;
			while (_links.ContainsKey(id)) id++;
			link = new Link(id, sender);
			SendControl(FlagConnectAck, 0, 0, sender);
			RegisterLink(link);
			return;
		}
		if ((flags & FlagConnectAck) != 0)
		{
			if (_connecting == null || !_connecting.Endpoint.Equals(sender)) return;
			link = _connecting;
			_connecting = null;
			RegisterLink(link);
			return;
		}
		if (link == null) return;

		if ((flags & FlagClose) != 0)
		{
			_links.Remove(link.Id.m_SteamID);
			OnDisconnected?.Invoke(link.Id.m_SteamID, "peer closed the connection");
			OnPeerDisconnected?.Invoke(link.Id, "peer closed the connection");
			return;
		}

		if ((flags & FlagAck) != 0)
		{
			if (laneIdx < 2)
			{
				LaneState lane = link.Lanes[laneIdx];
				if (lane.InFlight.TryGetValue(seq, out SentPacket sent))
				{
					lane.InFlight.Remove(seq);
					lane.PendingBytes = Math.Max(0, lane.PendingBytes - sent.PayloadBytes);
					float sampleMs = Math.Max(1f, (now - sent.SentAt) * 1000f);
					link.RttMs = link.RttMs * 0.8f + sampleMs * 0.2f;
				}
			}
			return;
		}


		int payloadLen = data.Length - HeaderBytes;
		if ((flags & FlagReliable) == 0)
		{
			byte[] payload = new byte[payloadLen];
			Buffer.BlockCopy(data, HeaderBytes, payload, 0, payloadLen);
			DeliverMessage(link, payload);
			return;
		}

		if (laneIdx >= 2 || fragCount == 0 || fragIndex >= fragCount)
			return;

		// ACK immediately for reliable packet.
		SendControl(FlagAck, laneIdx, seq, sender);

		LaneState rLane = link.Lanes[laneIdx];
		if (seq < rLane.ExpectedRecvSeq || rLane.OutOfOrder.ContainsKey(seq))
			return;

		// Pack fragment metadata + payload so ordered delivery can reassemble multi-fragment messages cleanly.
		byte[] entry = new byte[4 + payloadLen];
		entry[0] = (byte)fragIndex;
		entry[1] = (byte)(fragIndex >> 8);
		entry[2] = (byte)fragCount;
		entry[3] = (byte)(fragCount >> 8);
		Buffer.BlockCopy(data, HeaderBytes, entry, 4, payloadLen);
		rLane.OutOfOrder[seq] = entry;

		// Drain contiguous sequence numbers in order.
		while (rLane.OutOfOrder.TryGetValue(rLane.ExpectedRecvSeq, out byte[] ready))
		{
			uint curSeq = rLane.ExpectedRecvSeq;
			rLane.OutOfOrder.Remove(curSeq);
			rLane.ExpectedRecvSeq++;

			ushort fi = (ushort)(ready[0] | (ready[1] << 8));
			ushort fc = (ushort)(ready[2] | (ready[3] << 8));
			int len = ready.Length - 4;

			if (fc == 1)
			{
				byte[] msg = new byte[len];
				Buffer.BlockCopy(ready, 4, msg, 0, len);
				DeliverMessage(link, msg);
			}
			else
			{
				uint baseSeq = curSeq - fi;
				if (!rLane.Fragments.TryGetValue(baseSeq, out FragmentBucket bucket))
				{
					bucket = new FragmentBucket
					{
						Parts = new byte[fc][],
						CreatedAt = now
					};
					rLane.Fragments[baseSeq] = bucket;
				}
				if (fi < bucket.Parts.Length && bucket.Parts[fi] == null)
				{
					byte[] part = new byte[len];
					Buffer.BlockCopy(ready, 4, part, 0, len);
					bucket.Parts[fi] = part;
					bucket.Received++;
					bucket.TotalBytes += len;
				}
				if (bucket.Received == bucket.Parts.Length)
				{
					rLane.Fragments.Remove(baseSeq);
					byte[] assembled = new byte[bucket.TotalBytes];
					int pos = 0;
					for (int p = 0; p < bucket.Parts.Length; p++)
					{
						byte[] part = bucket.Parts[p];
						Buffer.BlockCopy(part, 0, assembled, pos, part.Length);
						pos += part.Length;
					}
					DeliverMessage(link, assembled);
				}
			}
		}
	}

	private void RegisterLink(Link link)
	{
		_links.Add(link.Id.m_SteamID, link);
		MpLog.Info($"[LocalUdp] connected to {link.Endpoint}");
		OnConnected?.Invoke(link.Id.m_SteamID);
		OnPeerConnected?.Invoke(link.Id);
	}

	private void DeliverMessage(Link link, byte[] payload)
	{
		try
		{
			OnMessage?.Invoke(link.Id.m_SteamID, payload, 0, payload.Length);
			OnPeerMessage?.Invoke(link.Id, new NetReader(payload, 0, payload.Length));
		}
		catch (Exception ex)
		{
			MpLog.Error("[LocalUdp] while handling a message: " + ex);
		}
	}

	private void SendControl(byte flags, byte lane, uint seq, IPEndPoint ep)
	{
		if (ep == null) return;
		byte[] frame = new byte[HeaderBytes];
		frame[0] = flags;
		frame[1] = lane;
		WriteUInt32(frame, 2, seq);
		SendRaw(frame, ep);
	}

	private static byte[] BuildFrame(byte flags, byte lane, uint seq, ushort fragIndex, ushort fragCount, byte[] src, int offset, int count)
	{
		byte[] frame = new byte[HeaderBytes + count];
		frame[0] = flags;
		frame[1] = lane;
		WriteUInt32(frame, 2, seq);
		WriteUInt16(frame, 6, fragIndex);
		WriteUInt16(frame, 8, fragCount);
		Buffer.BlockCopy(src, offset, frame, HeaderBytes, count);
		return frame;
	}

	private void SendRaw(byte[] frame, IPEndPoint ep)
	{
		if (_udp == null || ep == null) return;
		try
		{
			_udp.Send(frame, frame.Length, ep);
		}
		catch (SocketException)
		{
		}
		catch (ObjectDisposedException)
		{
		}
	}

	public int SteamPingMs(CSteamID remote) => PingMs(remote.m_SteamID);
	public int PingMs(ulong peerId) => _links.TryGetValue(peerId, out var link) ? Mathf.RoundToInt(link.RttMs) : -1;
	public int PendingReliableBytes(CSteamID remote) => PendingReliableBytes(remote.m_SteamID);
	public int PendingReliableBytes(ulong peerId) => _links.TryGetValue(peerId, out var link)
		? (int)Math.Min(int.MaxValue, link.Pending) : int.MaxValue;

	public int PendingReliableBytes()
	{
		if (!Connected) return int.MaxValue;
		long sum = 0;
		foreach (Link link in _links.Values) sum += link.Pending;
		return (int)Math.Min(int.MaxValue, sum);
	}

	public bool TryStatus(CSteamID remote, out SteamNetConnectionRealTimeStatus_t status)
	{
		status = default;
		if (!IsConnected(remote)) return false;
		status.m_nPing = SteamPingMs(remote);
		status.m_cbPendingReliable = PendingReliableBytes(remote);
		return true;
	}

	public void Close(ulong peerId, string reason) => Close(new CSteamID(peerId), reason);

	public void Close(CSteamID remote, string reason)
	{
		if (!_links.TryGetValue(remote.m_SteamID, out Link link)) return;
		SendControl(FlagClose, 0, 0, link.Endpoint);
		_links.Remove(remote.m_SteamID);
	}

	public void Close(string reason)
	{
		foreach (Link link in _links.Values) SendControl(FlagClose, 0, 0, link.Endpoint);
		_links.Clear();
		_connecting = null;
		_listening = false;
		try
		{
			_udp?.Close();
		}
		catch
		{
		}
		_udp = null;
	}

	private static void WriteUInt32(byte[] buf, int offset, uint val)
	{
		buf[offset] = (byte)val;
		buf[offset + 1] = (byte)(val >> 8);
		buf[offset + 2] = (byte)(val >> 16);
		buf[offset + 3] = (byte)(val >> 24);
	}

	private static void WriteUInt16(byte[] buf, int offset, ushort val)
	{
		buf[offset] = (byte)val;
		buf[offset + 1] = (byte)(val >> 8);
	}

	private static uint ReadUInt32(byte[] buf, int offset) =>
		(uint)(buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24));

	private static ushort ReadUInt16(byte[] buf, int offset) =>
		(ushort)(buf[offset] | (buf[offset + 1] << 8));
}
