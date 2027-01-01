using System;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.UI;
using Newtonsoft.Json.Linq;
using Steamworks;
using UnityEngine;

namespace COTL_MP_Steam.Session;

internal static class RichPresence
{
	private const int PartyMax = 4;

	private const float RefreshSeconds = 5f;

	private const string SecretPrefix = "lobby:";

	private const float AskSeconds = 30f;

	private static DiscordIpc _discord;

	private static SteamLobby _lobby;

	private static long _startedAt;

	private static float _nextRefresh;

	private static string _lastSteamStatus;

	public static event Action<CSteamID> OnJoinLobby;

	public static void Init()
	{
		string text = Plugin.DiscordApplicationId.Value.Trim();
		if (text.Length == 0)
		{
			MpLog.Info("Discord presence off: Discord.ApplicationId is empty");
			return;
		}
		_discord = new DiscordIpc(text);
		_discord.OnJoin += HandleJoin;
		_discord.OnJoinRequest += HandleJoinRequest;
		if (Plugin.DiscordRegisterLaunchHandler.Value)
		{
			DiscordLaunchHandler.Register(text);
		}
	}

	public static void Refresh(SteamLobby lobby)
	{
		_lobby = lobby;
		if (!MpSession.Active || lobby == null || !lobby.InLobby)
		{
			Clear();
			return;
		}
		int num = Math.Max(0, lobby.MemberCount - 1);
		string text = ((num == 0) ? "Hosting an Online Lobby" : string.Format("Playing with {0} {1} via COTL MP Steam", num, (num == 1) ? "friend" : "friends"));
		string text2 = LocationText.Current() ?? (MpSession.IsHost ? "Host" : "Guest");
		if (_startedAt == 0L)
		{
			_startedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		}
		SetSteam(text + " - " + text2, lobby);
		SetDiscord(text, text2, lobby);
	}

	public static void Tick()
	{
		_discord?.Tick();
		if (MpSession.Active && !(Time.unscaledTime < _nextRefresh))
		{
			_nextRefresh = Time.unscaledTime + 5f;
			Refresh(_lobby);
		}
	}

	public static void Shutdown()
	{
		Clear();
		_discord?.Close();
	}

	private static void Clear()
	{
		_startedAt = 0L;
		_discord?.SetActivity(null);
		if (_lastSteamStatus != null)
		{
			_lastSteamStatus = null;
			SteamFriends.SetRichPresence("status", null);
			SteamFriends.SetRichPresence("steam_player_group", null);
			SteamFriends.SetRichPresence("steam_player_group_size", null);
		}
	}

	private static void SetSteam(string details, SteamLobby lobby)
	{
		string text = lobby.Lobby.m_SteamID.ToString();
		string text2 = details + "|" + text + "|" + lobby.MemberCount;
		if (!(text2 == _lastSteamStatus))
		{
			_lastSteamStatus = text2;
			SteamFriends.SetRichPresence("status", details);
			SteamFriends.SetRichPresence("steam_player_group", text);
			SteamFriends.SetRichPresence("steam_player_group_size", lobby.MemberCount.ToString());
		}
	}

	private static void SetDiscord(string details, string state, SteamLobby lobby)
	{
		if (_discord != null)
		{
			string text = lobby.Lobby.m_SteamID.ToString();
			JObject jObject = new JObject();
			jObject["details"] = details;
			jObject["state"] = state;
			jObject["timestamps"] = new JObject { ["start"] = _startedAt };
			jObject["party"] = new JObject
			{
				["id"] = text,
				["size"] = new JArray(lobby.MemberCount, PartyMax)
			};
			JObject jObject2 = jObject;
			if (CanInvite(lobby))
			{
				jObject2["secrets"] = new JObject { ["join"] = "lobby:" + text };
			}
			string text2 = Plugin.DiscordLargeImageKey.Value.Trim();
			if (text2.Length > 0)
			{
				jObject2["assets"] = new JObject
				{
					["large_image"] = text2,
					["large_text"] = "COTL MP Steam"
				};
			}
			_discord.SetActivity(jObject2);
		}
	}

	private static bool CanInvite(SteamLobby lobby)
	{
		if (MpSession.IsHost && lobby != null && lobby.InLobby && lobby.Joinable)
		{
			return lobby.MemberCount < 2;
		}
		return false;
	}

	private static void HandleJoin(string secret)
	{
		if (!secret.StartsWith("lobby:") || !ulong.TryParse(secret.Substring("lobby:".Length), out var result))
		{
			MpLog.Warn("Discord join with an unreadable secret");
			return;
		}
		MpLog.Info($"Discord asks to join lobby {result}");
		OnJoinLobby?.Invoke(new CSteamID(result));
	}

	private static void HandleJoinRequest(string userId, string userName)
	{
		if (userId.Length == 0)
		{
			return;
		}
		if (!CanInvite(_lobby))
		{
			MpLog.Info(userName + " asked to join via Discord but there is no open lobby");
			_discord.Respond(userId, accept: false);
			return;
		}
		MpLog.Info(userName + " asks to join via Discord");
		Toasts.Ask(Tone.Info, "@", Lang.Get("MP/Toast/DiscordAsk", userName), Lang.Get("MP/Toast/LetIn"), Lang.Get("MP/Toast/Decline"), 30f, () =>
		{
			_discord?.Respond(userId, CanInvite(_lobby));
		}, () =>
		{
			_discord?.Respond(userId, accept: false);
		});
	}
}
