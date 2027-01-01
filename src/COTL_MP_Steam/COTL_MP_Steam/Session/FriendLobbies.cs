using System;
using System.Collections.Generic;
using System.Globalization;
using COTL_MP_Steam.Net;
using Steamworks;
using UnityEngine;

namespace COTL_MP_Steam.Session;

internal sealed class FriendLobbies : IDisposable
{
	private const float ResolveGraceSeconds = 4f;

	private const string ConnectPrefix = "+connect_lobby";

	private readonly Callback<LobbyDataUpdate_t> _updated;

	private readonly HashSet<ulong> _resolved = new HashSet<ulong>();

	private readonly Dictionary<ulong, float> _asked = new Dictionary<ulong, float>();

	public bool Dirty { get; set; }

	public FriendLobbies()
	{
		_updated = Callback<LobbyDataUpdate_t>.Create((LobbyDataUpdate_t update) =>
		{
			_resolved.Add(update.m_ulSteamIDLobby);
			Dirty = true;
		});
	}

	public void Dispose()
	{
		_updated.Dispose();
	}

	public List<FriendEntry> Scan()
	{
		Dirty = false;
		List<FriendEntry> list = new List<FriendEntry>();
		uint appId = SteamUtils.GetAppID().m_AppId;
		int friendCount = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
		for (int i = 0; i < friendCount; i++)
		{
			CSteamID friendByIndex = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
			if (SteamFriends.GetFriendGamePlayed(friendByIndex, out var pFriendGameInfo) && pFriendGameInfo.m_gameID.IsValid() && pFriendGameInfo.m_gameID.AppID().m_AppId == appId)
			{
				FriendEntry friendEntry = Describe(friendByIndex, pFriendGameInfo);
				if (friendEntry != null)
				{
					list.Add(friendEntry);
				}
			}
		}
		list.Sort(Compare);
		return list;
	}

	private FriendEntry Describe(CSteamID friend, FriendGameInfo_t info)
	{
		FriendEntry friendEntry = new FriendEntry
		{
			Friend = friend,
			Name = SteamFriends.GetFriendPersonaName(friend),
			Status = FriendStatus.Solo
		};
		CSteamID cSteamID = info.m_steamIDLobby;
		if (!cSteamID.IsValid())
		{
			cSteamID = ReadConnectLobby(friend);
		}
		if (!cSteamID.IsValid())
		{
			return friendEntry;
		}
		SteamMatchmaking.RequestLobbyData(cSteamID);
		string lobbyData = SteamMatchmaking.GetLobbyData(cSteamID, "mod");
		if (lobbyData.Length == 0 && !IsResolved(cSteamID))
		{
			return null;
		}
		if (lobbyData != "InfernoDragon0.cotl.COTL_MP_Steam")
		{
			return friendEntry;
		}
		CSteamID lobbyOwner = SteamMatchmaking.GetLobbyOwner(cSteamID);
		if (lobbyOwner.IsValid() && lobbyOwner != friend)
		{
			friendEntry.Status = FriendStatus.InSession;
			return friendEntry;
		}
		friendEntry.Status = FriendStatus.Hosting;
		friendEntry.Lobby = cSteamID;
		friendEntry.Players = Math.Max(1, ReadInt(cSteamID, "players", 1));
		friendEntry.Max = ReadInt(cSteamID, "max", 0);
		friendEntry.Day = ReadInt(cSteamID, "day", 0);
		friendEntry.Version = SteamMatchmaking.GetLobbyData(cSteamID, "ver");
		int num = ReadInt(cSteamID, "proto", -1);
		friendEntry.VersionMismatch = friendEntry.Version != Plugin.PluginVer || num != Protocol.Version;
		return friendEntry;
	}

	private bool IsResolved(CSteamID lobby)
	{
		if (_resolved.Contains(lobby.m_SteamID))
		{
			return true;
		}
		float unscaledTime = Time.unscaledTime;
		if (!_asked.TryGetValue(lobby.m_SteamID, out var value))
		{
			_asked[lobby.m_SteamID] = unscaledTime;
			return false;
		}
		return unscaledTime - value >= 4f;
	}

	private static int ReadInt(CSteamID lobby, string key, int fallback)
	{
		if (!int.TryParse(SteamMatchmaking.GetLobbyData(lobby, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
		{
			return fallback;
		}
		return result;
	}

	public static CSteamID FindLobby(CSteamID friend)
	{
		if (SteamFriends.GetFriendGamePlayed(friend, out var pFriendGameInfo) && pFriendGameInfo.m_steamIDLobby.IsValid())
		{
			return pFriendGameInfo.m_steamIDLobby;
		}
		return ReadConnectLobby(friend);
	}

	private static CSteamID ReadConnectLobby(CSteamID friend)
	{
		string friendRichPresence = SteamFriends.GetFriendRichPresence(friend, "connect");
		if (string.IsNullOrEmpty(friendRichPresence))
		{
			return CSteamID.Nil;
		}
		string[] array = friendRichPresence.Split(' ');
		for (int i = 0; i + 1 < array.Length; i++)
		{
			if (!(array[i] != "+connect_lobby"))
			{
				if (!ulong.TryParse(array[i + 1], out var result))
				{
					return CSteamID.Nil;
				}
				return new CSteamID(result);
			}
		}
		return CSteamID.Nil;
	}

	private static int Compare(FriendEntry a, FriendEntry b)
	{
		int num = a.Status.CompareTo(b.Status);
		if (num == 0)
		{
			return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
		}
		return num;
	}
}
