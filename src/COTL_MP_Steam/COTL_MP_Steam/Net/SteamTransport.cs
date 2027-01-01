using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BepInEx.Configuration;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Sync;
using Steamworks;

namespace COTL_MP_Steam.Net;

internal sealed class SteamTransport : ITransport
{
	private static class Flat
	{
		[DllImport("steam_api64", CallingConvention = CallingConvention.Cdecl)]
		public static extern IntPtr SteamAPI_SteamNetworkingSockets_SteamAPI_v012();

		[DllImport("steam_api64", CallingConvention = CallingConvention.Cdecl)]
		public static extern void SteamAPI_ISteamNetworkingSockets_SendMessages(IntPtr self, int count, IntPtr[] messages, long[] results);
	}

	private sealed class Link
	{
		public HSteamNetConnection Connection;

		public CSteamID Remote;

		public bool Connected;

		public bool Lanes;

		public readonly Queue<byte[]> Backlog = new Queue<byte[]>();

		public readonly Queue<byte[]> BulkBacklog = new Queue<byte[]>();

		public long BacklogBytes;

		public bool BacklogReported;

		public void ClearBacklog()
		{
			Backlog.Clear();
			BulkBacklog.Clear();
			BacklogBytes = 0L;
			BacklogReported = false;
		}
	}

	private const int ReceiveBatchSize = 32;

	private const int MaxMessagesPerPump = 512;

	private const int SendBufferBytes = 4194304;

	private const int DefaultRateKB = 2048;

	private const int MinRateKB = 128;

	private const int MaxRateKB = 16384;

	private const ushort BulkLane = 1;

	private const int FakeReorderDelayMs = 50;

	private const int FakeDuplicateDelayMs = 50;

	private static readonly int OffsetSize = (int)Marshal.OffsetOf(typeof(SteamNetworkingMessage_t), "m_cbSize");

	private static readonly int OffsetConnection = (int)Marshal.OffsetOf(typeof(SteamNetworkingMessage_t), "m_conn");

	private static readonly int OffsetFlags = (int)Marshal.OffsetOf(typeof(SteamNetworkingMessage_t), "m_nFlags");

	private static readonly int OffsetLane = (int)Marshal.OffsetOf(typeof(SteamNetworkingMessage_t), "m_idxLane");

	private static bool _relayInitialised;

	private static bool _simulating;

	private readonly IntPtr[] _messagePointers = new IntPtr[ReceiveBatchSize];

	private readonly SteamNetworkingConfigValue_t[] _noOptions = new SteamNetworkingConfigValue_t[0];

	private byte[] _receiveBuffer = new byte[16384];

	private readonly List<Link> _links = new List<Link>();

	private readonly List<Link> _pumping = new List<Link>();

	private IntPtr _flatSockets;

	private Callback<SteamNetConnectionStatusChangedCallback_t> _statusCallback;

	private HSteamListenSocket _listenSocket = HSteamListenSocket.Invalid;

	public bool IsLocalLoopback => false;

	public int MaxLinks { get; set; } = 1;

	public bool Listening => _listenSocket != HSteamListenSocket.Invalid;

	public bool HasConnection => _links.Count > 0;

	public bool Connected => _links.Exists((Link link) => link.Connected);

	public event Action<ulong> OnConnected;

	public event Action<ulong, string> OnDisconnected;

	public event Action<ulong, byte[], int, int> OnMessage;

	public event Action<CSteamID> OnPeerConnected;

	public event Action<CSteamID, string> OnPeerDisconnected;

	public event Action<CSteamID, NetReader> OnPeerMessage;

	private void EnsureCallbacks()
	{
		if (_statusCallback == null)
		{
			_statusCallback = Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnStatusChanged);
			if (!_relayInitialised)
			{
				SteamNetworkingUtils.InitRelayNetworkAccess();
				_relayInitialised = true;
			}
		}
	}

	private Link Find(CSteamID remote)
	{
		return _links.Find((Link link) => link.Remote == remote);
	}

	private Link Find(HSteamNetConnection connection)
	{
		return _links.Find((Link link) => link.Connection == connection);
	}

	public bool IsConnected(CSteamID remote)
	{
		return Find(remote)?.Connected ?? false;
	}

	public bool IsConnected(ulong peerId)
	{
		return IsConnected(new CSteamID(peerId));
	}

	public void Connect(ulong hostPeerId)
	{
		Connect(new CSteamID(hostPeerId));
	}

	public int PingMs(ulong peerId)
	{
		return SteamPingMs(new CSteamID(peerId));
	}

	public int PendingReliableBytes(ulong peerId)
	{
		return PendingReliableBytes(new CSteamID(peerId));
	}

	public void Close(ulong peerId, string reason)
	{
		Close(new CSteamID(peerId), reason);
	}

	private static int RateKB()
	{
		int val = ((Plugin.NetworkSendRateKB != null) ? Plugin.NetworkSendRateKB.Value : 2048);
		return Math.Max(128, Math.Min(16384, val));
	}

	public void ApplySendRate()
	{
		ApplyNetworkConfig();
		if (!HasConnection)
		{
			return;
		}
		int value = RateKB() * 1024;
		bool flag = true;
		foreach (Link link in _links)
		{
			flag &= SetConnectionInt(link.Connection, ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin, value) & SetConnectionInt(link.Connection, ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax, value);
		}
		if (flag)
		{
			MpLog.Info($"send rate on the open connections is now {RateKB()} KB/s");
		}
		else
		{
			MpLog.Warn("could not change the send rate on the open connections; it applies to the next session");
		}
	}

	private static bool SetConnectionInt(HSteamNetConnection connection, ESteamNetworkingConfigValue key, int value)
	{
		IntPtr intPtr = Marshal.AllocHGlobal(4);
		try
		{
			Marshal.WriteInt32(intPtr, value);
			return SteamNetworkingUtils.SetConfigValue(key, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Connection, new IntPtr(connection.m_HSteamNetConnection), ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, intPtr);
		}
		finally
		{
			Marshal.FreeHGlobal(intPtr);
		}
	}

	private static void ApplyNetworkConfig()
	{
		int num = RateKB();
		int value = num * 1024;
		if (SetGlobalInt(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendBufferSize, 4194304) & SetGlobalInt(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin, value) & SetGlobalInt(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax, value))
		{
			MpLog.Info($"Steam send rate {num} KB/s, send buffer {4} MB");
		}
		else
		{
			MpLog.Warn("could not apply the Steam send rate and buffer; Steam's defaults apply (256 KB/s, 512 KB)");
		}
	}

	private static void ApplySimulation()
	{
		int num = Math.Max(0, (Plugin.FakeRoundTripMs != null) ? Plugin.FakeRoundTripMs.Value : 0);
		float num2 = Percent(Plugin.FakeLossPercent);
		float num3 = Percent(Plugin.FakeReorderPercent);
		float num4 = Percent(Plugin.FakeDuplicatePercent);
		int num5 = Math.Max(0, (Plugin.FakeRateLimitKB != null) ? Plugin.FakeRateLimitKB.Value : 0);
		bool flag = num > 0 || num2 > 0f || num3 > 0f || num4 > 0f || num5 > 0;
		if (!flag && !_simulating)
		{
			return;
		}
		bool flag2 = SetGlobalInt(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakePacketLag_Send, num / 2) & SetGlobalInt(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakePacketLag_Recv, num - num / 2) & SetGlobalFloat(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakePacketLoss_Send, num2) & SetGlobalFloat(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakePacketLoss_Recv, num2) & SetGlobalFloat(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakePacketReorder_Send, num3) & SetGlobalFloat(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakePacketReorder_Recv, num3) & SetGlobalInt(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakePacketReorder_Time, 50) & SetGlobalFloat(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakePacketDup_Send, num4) & SetGlobalFloat(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakePacketDup_Recv, num4) & SetGlobalInt(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakePacketDup_TimeMax, 50) & SetGlobalInt(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakeRateLimit_Send_Rate, num5 * 1024) & SetGlobalInt(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakeRateLimit_Recv_Rate, num5 * 1024);
		_simulating = flag;
		if (!flag)
		{
			MpLog.Info(flag2 ? "network simulation off" : "could not fully switch the network simulation off; restart the game to be sure");
			return;
		}
		string text = $"+{num} ms round trip, {num2}% lost, {num3}% reordered, {num4}% duplicated each way" + ((num5 > 0) ? $", capped at {num5} KB/s" : "");
		if (flag2)
		{
			MpLog.Warn("simulating a bad network on this machine (NetworkDebug config): " + text);
		}
		else
		{
			MpLog.Warn("only part of the NetworkDebug simulation could be applied; asked for " + text);
		}
	}

	private static float Percent(ConfigEntry<float> entry)
	{
		float val = entry?.Value ?? 0f;
		return Math.Max(0f, Math.Min(100f, val));
	}

	private static bool SetGlobalFloat(ESteamNetworkingConfigValue key, float value)
	{
		IntPtr intPtr = Marshal.AllocHGlobal(4);
		try
		{
			Marshal.Copy(new float[1] { value }, 0, intPtr, 1);
			return SteamNetworkingUtils.SetConfigValue(key, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Global, IntPtr.Zero, ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Float, intPtr);
		}
		finally
		{
			Marshal.FreeHGlobal(intPtr);
		}
	}

	private static bool SetGlobalInt(ESteamNetworkingConfigValue key, int value)
	{
		IntPtr intPtr = Marshal.AllocHGlobal(4);
		try
		{
			Marshal.WriteInt32(intPtr, value);
			return SteamNetworkingUtils.SetConfigValue(key, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Global, IntPtr.Zero, ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, intPtr);
		}
		finally
		{
			Marshal.FreeHGlobal(intPtr);
		}
	}

	public void Listen()
	{
		EnsureCallbacks();
		if (!Listening)
		{
			ApplyNetworkConfig();
			ApplySimulation();
			_listenSocket = SteamNetworkingSockets.CreateListenSocketP2P(0, 0, _noOptions);
			MpLog.Info(Listening ? "listening for peers" : "failed to create the listen socket");
		}
	}

	public void Connect(CSteamID host)
	{
		EnsureCallbacks();
		if (!HasConnection)
		{
			ApplyNetworkConfig();
			ApplySimulation();
			SteamNetworkingIdentity identityRemote = default;
			identityRemote.SetSteamID(host);
			HSteamNetConnection hSteamNetConnection = SteamNetworkingSockets.ConnectP2P(ref identityRemote, 0, 0, _noOptions);
			if (hSteamNetConnection == HSteamNetConnection.Invalid)
			{
				MpLog.Info("failed to start the connection");
				return;
			}
			_links.Add(new Link
			{
				Connection = hSteamNetConnection,
				Remote = host
			});
			MpLog.Info($"connecting to {host.m_SteamID}");
		}
	}

	private void OnStatusChanged(SteamNetConnectionStatusChangedCallback_t change)
	{
		ESteamNetworkingConnectionState eState = change.m_info.m_eState;
		CSteamID steamID = change.m_info.m_identityRemote.GetSteamID();
		switch (eState)
		{
		case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting:
			if (Listening && Find(change.m_hConn) == null)
			{
				if (_links.Count >= MaxLinks || Find(steamID) != null)
				{
					SteamNetworkingSockets.CloseConnection(change.m_hConn, 0, "session is full", bEnableLinger: false);
					MpLog.Info($"refused peer {steamID.m_SteamID}; {_links.Count} of {MaxLinks} links in use");
				}
				else if (SteamNetworkingSockets.AcceptConnection(change.m_hConn) == EResult.k_EResultOK)
				{
					_links.Add(new Link
					{
						Connection = change.m_hConn,
						Remote = steamID
					});
					MpLog.Info($"accepted {steamID.m_SteamID}");
				}
				else
				{
					SteamNetworkingSockets.CloseConnection(change.m_hConn, 0, "accept failed", bEnableLinger: false);
					MpLog.Warn($"could not accept {steamID.m_SteamID}");
				}
			}
			break;
		case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
		{
			Link link2 = Find(change.m_hConn);
			if (link2 != null)
			{
				link2.Connected = true;
				link2.ClearBacklog();
				ConfigureLanes(link2);
				MpLog.Info($"connected to {steamID.m_SteamID}" + (link2.Lanes ? "; bulk traffic on its own lane" : ""));
				OnConnected?.Invoke(link2.Remote.m_SteamID);
				OnPeerConnected?.Invoke(link2.Remote);
			}
			break;
		}
		case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
		case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
		{
			Link link = Find(change.m_hConn);
			if (link != null)
			{
				string arg = ((eState == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer) ? "peer closed the connection" : ("connection problem: " + change.m_info.m_szEndDebug));
				SteamNetworkingSockets.CloseConnection(link.Connection, 0, null, bEnableLinger: false);
				Drop(link);
				OnDisconnected?.Invoke(link.Remote.m_SteamID, arg);
				OnPeerDisconnected?.Invoke(link.Remote, arg);
			}
			break;
		}
		case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_FindingRoute:
			break;
		}
	}

	private void Drop(Link link)
	{
		link.Connected = false;
		link.ClearBacklog();
		_links.Remove(link);
	}

	private void ConfigureLanes(Link link)
	{
		link.Lanes = false;
		try
		{
			if (_flatSockets == IntPtr.Zero)
			{
				_flatSockets = Flat.SteamAPI_SteamNetworkingSockets_SteamAPI_v012();
			}
			if (_flatSockets == IntPtr.Zero)
			{
				MpLog.Info("no flat sockets interface; bulk traffic shares the gameplay lane");
				return;
			}
			int[] array = new int[2] { 0, 1 };
			ushort[] array2 = new ushort[2] { 1, 1 };
			EResult eResult = SteamNetworkingSockets.ConfigureConnectionLanes(link.Connection, 2, out array[0], out array2[0]);
			if (eResult != EResult.k_EResultOK)
			{
				MpLog.Warn($"could not configure connection lanes: {eResult}; bulk traffic shares the gameplay lane");
			}
			else
			{
				link.Lanes = true;
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("connection lanes unavailable: " + ex.Message);
		}
	}

	public void Send(CSteamID target, NetWriter writer, bool reliable, bool bulk)
	{
		Send(target.m_SteamID, writer.Buffer, 0, writer.Length, reliable, bulk);
	}

	public void Send(ulong peerId, byte[] buffer, int offset, int length, bool reliable, bool bulk = false)
	{
		Link link = Find(new CSteamID(peerId));
		if (link == null || !link.Connected)
		{
			return;
		}
		if (length > 524288)
		{
			MpLog.Error($"dropping a {length} byte message; the cap is {524288}");
			return;
		}
		byte[] sendBuf = buffer;
		if (offset != 0)
		{
			sendBuf = new byte[length];
			Buffer.BlockCopy(buffer, offset, sendBuf, 0, length);
		}
		if (!reliable)
		{
			Push(link, sendBuf, length, reliable: false);
			return;
		}
		bool flag = bulk && link.Lanes;
		Queue<byte[]> queue = (flag ? link.BulkBacklog : link.Backlog);
		if (queue.Count != 0 || (flag ? PushBulk(link, sendBuf, length) : Push(link, sendBuf, length, reliable: true)) == EResult.k_EResultLimitExceeded)
		{
			byte[] array = new byte[length];
			Buffer.BlockCopy(buffer, offset, array, 0, length);
			queue.Enqueue(array);
			link.BacklogBytes += length;
			if (!link.BacklogReported)
			{
				link.BacklogReported = true;
				MpLog.Info($"Steam send buffer to {link.Remote.m_SteamID} is full; holding reliable messages until it drains");
			}
		}
	}

	private static EResult Push(Link link, byte[] data, int length, bool reliable)
	{
		int nSendFlags = ((!reliable) ? 1 : 9);
		GCHandle gCHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
		try
		{
			EResult eResult = SteamNetworkingSockets.SendMessageToConnection(link.Connection, gCHandle.AddrOfPinnedObject(), (uint)length, nSendFlags, out var _);
			if (((eResult != EResult.k_EResultOK) & reliable) && eResult != EResult.k_EResultLimitExceeded)
			{
				MpLog.Warn($"reliable send failed: {eResult}");
			}
			return eResult;
		}
		finally
		{
			gCHandle.Free();
		}
	}

	private EResult PushBulk(Link link, byte[] data, int length)
	{
		IntPtr intPtr;
		try
		{
			intPtr = SteamNetworkingUtils.AllocateMessage(length);
		}
		catch (Exception ex)
		{
			MpLog.Warn("could not allocate a Steam message; bulk traffic joins the gameplay lane: " + ex.Message);
			link.Lanes = false;
			return Push(link, data, length, reliable: true);
		}
		if (intPtr == IntPtr.Zero)
		{
			return Push(link, data, length, reliable: true);
		}
		Marshal.Copy(data, 0, Marshal.ReadIntPtr(intPtr), length);
		Marshal.WriteInt32(intPtr, OffsetSize, length);
		Marshal.WriteInt32(intPtr, OffsetConnection, (int)link.Connection.m_HSteamNetConnection);
		Marshal.WriteInt32(intPtr, OffsetFlags, 9);
		Marshal.WriteInt16(intPtr, OffsetLane, 1);
		IntPtr[] messages = new IntPtr[1] { intPtr };
		long[] array = new long[1];
		Flat.SteamAPI_ISteamNetworkingSockets_SendMessages(_flatSockets, 1, messages, array);
		if (array[0] >= 0)
		{
			return EResult.k_EResultOK;
		}
		EResult eResult = (EResult)(-array[0]);
		if (eResult != EResult.k_EResultLimitExceeded)
		{
			MpLog.Warn($"bulk send failed: {eResult}");
		}
		return eResult;
	}

	private void FlushBacklog(Link link)
	{
		while (link.Backlog.Count > 0 && link.Connected)
		{
			byte[] array = link.Backlog.Peek();
			if (Push(link, array, array.Length, reliable: true) == EResult.k_EResultLimitExceeded)
			{
				break;
			}
			link.Backlog.Dequeue();
			link.BacklogBytes -= array.Length;
		}
		while (link.BulkBacklog.Count > 0 && link.Connected)
		{
			byte[] array2 = link.BulkBacklog.Peek();
			if ((link.Lanes ? PushBulk(link, array2, array2.Length) : Push(link, array2, array2.Length, reliable: true)) == EResult.k_EResultLimitExceeded)
			{
				break;
			}
			link.BulkBacklog.Dequeue();
			link.BacklogBytes -= array2.Length;
		}
		if (link.Backlog.Count == 0 && link.BulkBacklog.Count == 0 && link.BacklogReported)
		{
			link.BacklogReported = false;
			MpLog.Info($"Steam send buffer to {link.Remote.m_SteamID} drained; reliable messages flowing again");
		}
	}

	public void Pump()
	{
		if (!HasConnection)
		{
			return;
		}
		_pumping.Clear();
		_pumping.AddRange(_links);
		foreach (Link item in _pumping)
		{
			if (item.Connected && _links.Contains(item))
			{
				FlushBacklog(item);
				Receive(item);
			}
		}
	}

	private void Receive(Link link)
	{
		int budget = SyncMutants.CapReceivePumpAt32 ? ReceiveBatchSize : MaxMessagesPerPump;
		int drained = 0;
		while (drained < budget && link.Connected && _links.Contains(link))
		{
			int toAsk = Math.Min(ReceiveBatchSize, budget - drained);
			int num = SteamNetworkingSockets.ReceiveMessagesOnConnection(link.Connection, _messagePointers, toAsk);
			if (num <= 0)
			{
				break;
			}
			for (int i = 0; i < num; i++)
			{
				IntPtr intPtr = _messagePointers[i];
				if (!_links.Contains(link))
				{
					SteamNetworkingMessage_t.Release(intPtr);
					continue;
				}
				try
				{
					SteamNetworkingMessage_t steamNetworkingMessage_t = Marshal.PtrToStructure<SteamNetworkingMessage_t>(intPtr);
					int cbSize = steamNetworkingMessage_t.m_cbSize;
					if (cbSize > _receiveBuffer.Length)
					{
						_receiveBuffer = new byte[Math.Max(cbSize, _receiveBuffer.Length * 2)];
					}
					Marshal.Copy(steamNetworkingMessage_t.m_pData, _receiveBuffer, 0, cbSize);
					SteamNetworkingMessage_t.Release(intPtr);
					intPtr = IntPtr.Zero;
					byte[] payload = new byte[cbSize];
					Buffer.BlockCopy(_receiveBuffer, 0, payload, 0, cbSize);
					OnMessage?.Invoke(link.Remote.m_SteamID, payload, 0, cbSize);
					OnPeerMessage?.Invoke(link.Remote, new NetReader(payload, 0, cbSize));
				}
				catch (Exception ex)
				{
					if (intPtr != IntPtr.Zero)
					{
						SteamNetworkingMessage_t.Release(intPtr);
					}
					MpLog.Error("while handling a message: " + ex);
				}
			}
			drained += num;
			if (num < toAsk)
			{
				break;
			}
		}
		if (drained > ReceiveBatchSize)
		{
			FlightRecorder.RecordEvent("pump_burst_drained", new Dictionary<string, object>
			{
				["drained"] = drained,
				["budget"] = budget
			});
		}
	}

	public int SteamPingMs(CSteamID remote)
	{
		if (!TryStatus(remote, out var status))
		{
			return -1;
		}
		return status.m_nPing;
	}

	public int PendingReliableBytes(CSteamID remote)
	{
		Link link = Find(remote);
		if (link == null || !TryStatus(remote, out var status))
		{
			return int.MaxValue;
		}
		long num = status.m_cbPendingReliable + link.BacklogBytes;
		if (num <= int.MaxValue)
		{
			return (int)num;
		}
		return int.MaxValue;
	}

	public int PendingReliableBytes()
	{
		int num = -1;
		foreach (Link link in _links)
		{
			if (link.Connected)
			{
				num = Math.Max(num, PendingReliableBytes(link.Remote));
			}
		}
		if (num >= 0)
		{
			return num;
		}
		return int.MaxValue;
	}

	public bool TryStatus(CSteamID remote, out SteamNetConnectionRealTimeStatus_t status)
	{
		status = default;
		Link link = Find(remote);
		if (link == null || !link.Connected)
		{
			return false;
		}
		SteamNetConnectionRealTimeLaneStatus_t pLanes = default;
		return SteamNetworkingSockets.GetConnectionRealTimeStatus(link.Connection, ref status, 0, ref pLanes) == EResult.k_EResultOK;
	}

	public void Close(CSteamID remote, string reason)
	{
		Link link = Find(remote);
		if (link != null)
		{
			SteamNetworkingSockets.CloseConnection(link.Connection, 0, reason, bEnableLinger: true);
			Drop(link);
		}
	}

	public void Close(string reason)
	{
		foreach (Link link in _links)
		{
			SteamNetworkingSockets.CloseConnection(link.Connection, 0, reason, bEnableLinger: true);
			link.Connected = false;
			link.ClearBacklog();
		}
		_links.Clear();
		if (Listening)
		{
			SteamNetworkingSockets.CloseListenSocket(_listenSocket);
			_listenSocket = HSteamListenSocket.Invalid;
		}
	}
}
