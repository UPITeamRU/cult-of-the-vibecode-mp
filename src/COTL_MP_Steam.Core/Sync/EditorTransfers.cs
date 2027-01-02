using System;
using System.Collections.Generic;

namespace COTL_MP_Steam.Core.Sync;

// Each connection numbers its own transfers. A reconnect gets a fresh peer object.
internal sealed class EditorTransfers<TPeer> where TPeer : class
{
    internal const int MaxBytes = 64 * 1024 * 1024;
    internal const int MaxOpen = 4;
    internal const float IdleSeconds = 60f;

    private sealed class Transfer
    {
        public TPeer Peer;
        public int Id;
        public byte Channel;
        public byte[] Data;
        public int Received;
        public float LastProgress;
    }

    private readonly List<Transfer> _open = new(MaxOpen);

    private Transfer Find(TPeer peer, int id)
    {
        foreach (var transfer in _open)
            if (ReferenceEquals(transfer.Peer, peer) && transfer.Id == id) return transfer;
        return null;
    }

    public bool Begin(TPeer peer, int id, byte channel, int size, float now)
    {
        Expire(now);
        if (peer == null || size <= 0 || size > MaxBytes || _open.Count >= MaxOpen ||
            Find(peer, id) != null) return false;
        _open.Add(new Transfer
        {
            Peer = peer, Id = id, Channel = channel, Data = new byte[size], LastProgress = now
        });
        return true;
    }

    public bool Append(TPeer peer, int id, int offset, byte[] bytes, float now)
    {
        var transfer = Find(peer, id);
        if (transfer == null) return false;
        // The sender uses one reliable ordered lane. Never sum untrusted offsets.
        if (now - transfer.LastProgress >= IdleSeconds || offset != transfer.Received ||
            bytes == null || bytes.Length == 0 || bytes.Length > transfer.Data.Length - transfer.Received)
        {
            _open.Remove(transfer);
            return false;
        }
        Buffer.BlockCopy(bytes, 0, transfer.Data, offset, bytes.Length);
        transfer.Received += bytes.Length;
        transfer.LastProgress = now;
        return true;
    }

    public bool Finish(TPeer peer, int id, float now, out byte channel, out byte[] payload)
    {
        channel = 0;
        payload = null;
        var transfer = Find(peer, id);
        if (transfer == null) return false;
        _open.Remove(transfer);
        if (now - transfer.LastProgress >= IdleSeconds || transfer.Received != transfer.Data.Length)
            return false;
        channel = transfer.Channel;
        payload = transfer.Data;
        return true;
    }

    public void Expire(float now)
    {
        for (int i = _open.Count - 1; i >= 0; i--)
            if (now - _open[i].LastProgress >= IdleSeconds) _open.RemoveAt(i);
    }

    public void Disconnect(TPeer peer) => _open.RemoveAll(t => ReferenceEquals(t.Peer, peer));
    public void Clear() => _open.Clear();
}
