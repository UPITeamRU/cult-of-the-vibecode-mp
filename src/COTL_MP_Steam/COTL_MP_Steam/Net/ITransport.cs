using System;
using Steamworks;

namespace COTL_MP_Steam.Net;

/// <summary>
/// Mod-level transport contract extending the pure COTL_MP_Steam.Core.Transport.ITransport seam
/// with CSteamID / NetWriter / NetReader convenience methods used by MpSession.
/// </summary>
internal interface ITransport : COTL_MP_Steam.Core.Transport.ITransport
{
	bool IsLocalLoopback { get; }

	event Action<CSteamID> OnPeerConnected;
	event Action<CSteamID, string> OnPeerDisconnected;
	event Action<CSteamID, NetReader> OnPeerMessage;

	void Connect(CSteamID host);
	bool IsConnected(CSteamID remote);
	void Send(CSteamID target, NetWriter writer, bool reliable, bool bulk);
	void ApplySendRate();
	int SteamPingMs(CSteamID remote);
	int PendingReliableBytes(CSteamID remote);
	bool TryStatus(CSteamID remote, out SteamNetConnectionRealTimeStatus_t status);
	void Close(CSteamID remote, string reason);
}
