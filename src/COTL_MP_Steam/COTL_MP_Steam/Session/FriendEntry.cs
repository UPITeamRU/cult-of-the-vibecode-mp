using Steamworks;

namespace COTL_MP_Steam.Session;

internal sealed class FriendEntry
{
	public CSteamID Friend;

	public string Name = "";

	public FriendStatus Status;

	public CSteamID Lobby = CSteamID.Nil;

	public int Players = 1;

	public int Max;

	public int Day;

	public string Version = "";

	public bool VersionMismatch;

	public bool Full
	{
		get
		{
			if (Max > 0)
			{
				return Players >= Max;
			}
			return false;
		}
	}
}
