using Steamworks;

namespace COTL_MP_Steam.UI;

internal struct RosterRow
{
	public CSteamID Id;

	public string Name;

	public bool Self;

	public bool IsHost;

	public string Role;

	public int PingMs;

	public float JoinedAt;

	public bool Downloading;

	public float Progress;

	public string ProgressText;
}
