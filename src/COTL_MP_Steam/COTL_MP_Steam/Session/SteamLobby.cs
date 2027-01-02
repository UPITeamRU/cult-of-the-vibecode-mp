using System;
using System.Collections.Generic;
using System.Globalization;
using COTL_MP_Steam.Net;
using Steamworks;
using UnityEngine;

namespace COTL_MP_Steam.Session;

internal sealed class SteamLobby
{
	private const string ConnectArgument = "+connect_lobby";

	private const float OverlayGraceSeconds = 1.5f;

	private const float StatsSeconds = 5f;

	internal const string KeyMod = "mod";

	internal const string KeyVersion = "ver";

	internal const string KeyProtocol = "proto";

	internal const string KeyPlayers = "players";

	internal const string KeyMax = "max";

	internal const string KeyDay = "day";

	private CallResult<LobbyCreated_t> _createResult;

	private CallResult<LobbyEnter_t> _enterResult;

	private Callback<GameLobbyJoinRequested_t> _joinRequested;

	private Callback<GameOverlayActivated_t> _overlayActivated;

	private Callback<LobbyChatUpdate_t> _membersChanged;

	private float _inviteRequestedAt = -1f;

	private bool _overlaySeen;

	private float _nextStats;

	private readonly Dictionary<string, string> _published = new Dictionary<string, string>();

	public CSteamID Lobby { get; private set; } = CSteamID.Nil;

	public bool InLobby => Lobby != CSteamID.Nil;

	public int MemberCount
	{
		get
		{
			if (!InLobby)
			{
				return 0;
			}
			return SteamMatchmaking.GetNumLobbyMembers(Lobby);
		}
	}

	public bool Joinable { get; private set; }

	public event Action<CSteamID> OnCreated;

	public event Action<CSteamID> OnEnteredWithHost;

	public event Action<string> OnFailed;

	public event Action<CSteamID> OnJoinRequested;

	public event Action OnMembersChanged;

	public bool HasMember(CSteamID user)
	{
		if (!InLobby)
		{
			return false;
		}
		int numLobbyMembers = SteamMatchmaking.GetNumLobbyMembers(Lobby);
		for (int i = 0; i < numLobbyMembers; i++)
		{
			if (SteamMatchmaking.GetLobbyMemberByIndex(Lobby, i) == user)
			{
				return true;
			}
		}
		return false;
	}

	public void Init()
	{
		_createResult = CallResult<LobbyCreated_t>.Create(OnLobbyCreated);
		_enterResult = CallResult<LobbyEnter_t>.Create(OnLobbyEntered);
		_joinRequested = Callback<GameLobbyJoinRequested_t>.Create((GameLobbyJoinRequested_t request) =>
		{
			OnJoinRequested?.Invoke(request.m_steamIDLobby);
		});
		_overlayActivated = Callback<GameOverlayActivated_t>.Create((GameOverlayActivated_t change) =>
		{
			if (change.m_bActive != 0)
			{
				_overlaySeen = true;
			}
		});
		_membersChanged = Callback<LobbyChatUpdate_t>.Create((LobbyChatUpdate_t update) =>
		{
			if (InLobby && update.m_ulSteamIDLobby == Lobby.m_SteamID)
			{
				PublishStats();
				OnMembersChanged?.Invoke();
			}
		});
	}

	public void Create()
	{
		if (!InLobby)
		{
			int partySize = Plugin.PartySize;
			SteamAPICall_t hAPICall = SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, partySize);
			_createResult.Set(hAPICall);
		}
	}

	private void OnLobbyCreated(LobbyCreated_t result, bool ioFailure)
	{
		if (ioFailure || result.m_eResult != EResult.k_EResultOK)
		{
			OnFailed?.Invoke("lobby creation failed: " + result.m_eResult);
			return;
		}
		Lobby = new CSteamID(result.m_ulSteamIDLobby);
		_published.Clear();
		SteamMatchmaking.SetLobbyData(Lobby, "mod", "InfernoDragon0.cotl.COTL_MP_Steam");
		SteamMatchmaking.SetLobbyData(Lobby, "ver", Plugin.PluginVer);
		SteamMatchmaking.SetLobbyData(Lobby, "proto", Protocol.Version.ToString(CultureInfo.InvariantCulture));
		PublishStats();
		SetJoinable(joinable: true);
		MpLog.Info($"lobby {result.m_ulSteamIDLobby} created");
		OnCreated?.Invoke(Lobby);
	}

	public void Join(CSteamID lobby)
	{
		if (!InLobby)
		{
			SteamAPICall_t hAPICall = SteamMatchmaking.JoinLobby(lobby);
			_enterResult.Set(hAPICall);
		}
	}

	private void OnLobbyEntered(LobbyEnter_t result, bool ioFailure)
	{
		if (ioFailure || result.m_EChatRoomEnterResponse != 1)
		{
			OnFailed?.Invoke("could not enter the lobby: response " + result.m_EChatRoomEnterResponse);
			return;
		}
		Lobby = new CSteamID(result.m_ulSteamIDLobby);
		if (SteamMatchmaking.GetLobbyData(Lobby, "mod") != "InfernoDragon0.cotl.COTL_MP_Steam")
		{
			Leave();
			OnFailed?.Invoke("that lobby is not a COTL MP Steam session");
		}
		else
		{
			CSteamID lobbyOwner = SteamMatchmaking.GetLobbyOwner(Lobby);
			MpLog.Info($"entered lobby {result.m_ulSteamIDLobby}, host {lobbyOwner.m_SteamID}");
			OnEnteredWithHost?.Invoke(lobbyOwner);
		}
	}

	public void SetJoinable(bool joinable)
	{
		if (InLobby)
		{
			Joinable = joinable;
			SteamMatchmaking.SetLobbyJoinable(Lobby, joinable);
			if (joinable)
			{
				SteamFriends.SetRichPresence("connect", "+connect_lobby " + Lobby.m_SteamID);
			}
			else
			{
				SteamFriends.SetRichPresence("connect", null);
			}
		}
	}

	public void Invite()
	{
		if (InLobby)
		{
			if (!SteamUtils.IsOverlayEnabled())
			{
				MpSession.Say("the Steam overlay is disabled; enable it in Steam settings, or invite from the friends list");
				return;
			}
			_overlaySeen = false;
			_inviteRequestedAt = Time.realtimeSinceStartup;
			SteamFriends.ActivateGameOverlayInviteDialog(Lobby);
			MpLog.Info("invite dialog requested");
		}
	}

	public void PublishStats()
	{
		if (InLobby && !(SteamMatchmaking.GetLobbyOwner(Lobby) != SteamUser.GetSteamID()))
		{
			Publish("players", MemberCount);
			Publish("max", SteamMatchmaking.GetLobbyMemberLimit(Lobby));
			DataManager instance = DataManager.Instance;
			if (instance != null)
			{
				Publish("day", instance.CurrentDayIndex);
			}
		}
	}

	private void Publish(string key, int value)
	{
		string text = value.ToString(CultureInfo.InvariantCulture);
		if (!_published.TryGetValue(key, out var value2) || !(value2 == text))
		{
			_published[key] = text;
			SteamMatchmaking.SetLobbyData(Lobby, key, text);
		}
	}

	public void Tick()
	{
		if (InLobby && Time.realtimeSinceStartup >= _nextStats)
		{
			_nextStats = Time.realtimeSinceStartup + 5f;
			PublishStats();
		}
		if (!(_inviteRequestedAt < 0f))
		{
			if (_overlaySeen)
			{
				_inviteRequestedAt = -1f;
				MpLog.Info("invite dialog opened");
			}
			else if (!(Time.realtimeSinceStartup - _inviteRequestedAt < 1.5f))
			{
				_inviteRequestedAt = -1f;
				MpLog.Warn("invite dialog did not open; showing the friends list instead");
				MpSession.Say("invite dialog did not open; use the friends list (right-click a friend, Invite to Game)");
				SteamFriends.ActivateGameOverlay("friends");
			}
		}
	}

	public void Leave()
	{
		if (InLobby)
		{
			SteamMatchmaking.LeaveLobby(Lobby);
			Lobby = CSteamID.Nil;
			Joinable = false;
			_published.Clear();
			SteamFriends.ClearRichPresence();
			_inviteRequestedAt = -1f;
		}
	}

	public static bool TryReadLaunchLobby(out CSteamID lobby)
	{
		lobby = CSteamID.Nil;
		if (SteamApps.GetLaunchCommandLine(out var pszCommandLine, 1024) > 0 && TryParse(pszCommandLine.Split(' '), out lobby))
		{
			return true;
		}
		return TryParse(Environment.GetCommandLineArgs(), out lobby);
	}

	private static bool TryParse(string[] args, out CSteamID lobby)
	{
		lobby = CSteamID.Nil;
		for (int i = 0; i + 1 < args.Length; i++)
		{
			if (!(args[i] != "+connect_lobby"))
			{
				if (!ulong.TryParse(args[i + 1], out var result))
				{
					return false;
				}
				lobby = new CSteamID(result);
				return true;
			}
		}
		return false;
	}
}
