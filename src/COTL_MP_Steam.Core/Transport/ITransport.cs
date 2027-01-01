using System;

namespace COTL_MP_Steam.Core.Transport;

/// <summary>
/// Pure C# transport seam shared between SteamNetworkingSockets, LocalUdpTransport,
/// and deterministic headless test harnesses (VirtualChaosWire).
/// </summary>
public interface ITransport
{
    int MaxLinks { get; set; }
    bool Listening { get; }
    bool HasConnection { get; }
    bool Connected { get; }

    event Action<ulong> OnConnected;
    event Action<ulong, string> OnDisconnected;
    event Action<ulong, byte[], int, int> OnMessage;

    void Listen();
    void Connect(ulong hostPeerId);
    bool IsConnected(ulong peerId);
    void Send(ulong peerId, byte[] buffer, int offset, int length, bool reliable, bool bulk = false);
    void Pump();
    int PingMs(ulong peerId);
    int PendingReliableBytes(ulong peerId);
    int PendingReliableBytes();
    void Close(ulong peerId, string reason);
    void Close(string reason);
}
