using Steamworks;

namespace COTL_MP_Steam.Session;

internal sealed class RemotePeer
{
	public CSteamID SteamId;

	public string Name = "";

	public byte Slot;

	public bool Joined;

	public int RoundTripMs = -1;

	public int SteamPingMs = -1;

	public float ConnectedSince;
}
