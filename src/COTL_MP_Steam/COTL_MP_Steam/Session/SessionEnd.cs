using System;
using System.Globalization;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.UI;

namespace COTL_MP_Steam.Session;

internal sealed class SessionEnd
{
	public const string HostEnded = "the host ended the session";

	public const string GuestLeft = "the guest left";

	public const string Paused = "stopped from the pause menu";

	public const string HostToMenu = "the host returned to the main menu";

	public const string HostRestarting = "the host is restarting the session";

	public const string DownloadDeclined = "content download declined";

	public const string LeftWhileJoining = "left while joining";

	public const string HostClosedGame = "the host closed the game";

	public const string LeftGame = "left the game";

	public const string GuestRestarting = "the guest is restarting the game";

	public const string PromptFailed = "could not show the download prompt";

	public const string PeerClosed = "peer closed the connection";

	public const string ConnectionProblem = "connection problem";

	public const string DungeonOutOfSync = "the dungeon did not sync with the host";

	public const string NotCoopLobby = "that lobby is not a COTL MP Steam session";

	public const string LobbyResponse = "could not enter the lobby: response ";

	public const string LobbyCreation = "lobby creation failed";

	public const string Rejected = "rejected: ";

	private static readonly string[] SaveReasons = new string[6] { "save could not be serialised", "save size is not plausible", "save chunk out of range", "save incomplete", "the host's save could not be read", "the host's refreshed save could not be read" };

	public EndKind Kind;

	public Tone Tone;

	public string Icon = "i";

	public string Title;

	public string Detail;

	public string Pill;

	public string Headline;

	public string Small;

	public string Raw;

	public bool CanRejoin;

	public string Reason;

	public bool WasHost;

	public string Peer;

	public static SessionEnd Classify(string reason, bool isHost, string peer)
	{
		if (reason == null)
		{
			reason = "";
		}
		SessionEnd sessionEnd = (isHost ? ClassifyHost(reason, peer ?? "") : ClassifyGuest(reason, peer ?? ""));
		sessionEnd.Reason = reason;
		sessionEnd.WasHost = isHost;
		sessionEnd.Peer = peer ?? "";
		return sessionEnd;
	}

	public static void Present(SessionEnd end, string host, bool alreadyShown)
	{
		if ((end == null) | alreadyShown)
		{
			return;
		}
		switch (end.Kind)
		{
		case EndKind.Toast:
			Toasts.Show(end.Tone, end.Icon, end.Title, end.Detail);
			break;
		case EndKind.Panel:
			if (NetRunner.Instance != null)
			{
				NetRunner.Instance.WhenMenuReady(() =>
				{
					ShowPanel(end, host);
				});
			}
			else
			{
				ShowPanel(end, host);
			}
			break;
		}
	}

	private static void ShowPanel(SessionEnd end, string host)
	{
		if (!MpSession.Active)
		{
			HandshakePanel.ShowEnded(end, host);
		}
	}

	private static SessionEnd Silent()
	{
		return new SessionEnd
		{
			Kind = EndKind.Silent
		};
	}

	private static SessionEnd ToastOf(Tone tone, string icon, string title, string detail = null)
	{
		return new SessionEnd
		{
			Kind = EndKind.Toast,
			Tone = tone,
			Icon = icon,
			Title = title,
			Detail = detail
		};
	}

	private static SessionEnd PanelOf(Tone tone, string pill, string headline, string small, string raw = null, bool rejoin = false)
	{
		return new SessionEnd
		{
			Kind = EndKind.Panel,
			Tone = tone,
			Icon = ((tone == Tone.Info) ? "i" : "!"),
			Pill = pill,
			Headline = headline,
			Small = small,
			Raw = raw,
			CanRejoin = rejoin
		};
	}

	private static bool Is(string reason, string prefix)
	{
		return reason.StartsWith(prefix, StringComparison.Ordinal);
	}

	private static bool IsConnectionLoss(string reason)
	{
		if (!(reason == "peer closed the connection"))
		{
			return Is(reason, "connection problem");
		}
		return true;
	}

	private static bool IsSaveFailure(string reason)
	{
		string[] saveReasons = SaveReasons;
		foreach (string prefix in saveReasons)
		{
			if (Is(reason, prefix))
			{
				return true;
			}
		}
		return false;
	}

	private static SessionEnd ClassifyHost(string reason, string peer)
	{
		if (reason == "the host closed the game" || reason == "left the game")
		{
			return Silent();
		}
		string text = ((peer.Length > 0) ? peer : Lang.Get("MP/Join/TheHost"));
		switch (reason)
		{
		case "the guest left":
			return ToastOf(Tone.Warn, "−", Lang.Get("MP/Toast/PeerLeft", text));
		case "the guest is restarting the game":
			return ToastOf(Tone.Info, "⟳", Lang.Get("MP/Toast/Restarting", text), Lang.Get("MP/Toast/Restarting/Detail"));
		case "the host is restarting the session":
			return ToastOf(Tone.Info, "⟳", Lang.Get("MP/Toast/SessionRestarting"), Lang.Get("MP/Toast/SessionRestarting/Detail", text));
		case "stopped from the pause menu":
		case "the host returned to the main menu":
		case "content download declined":
		case "left while joining":
			return ToastOf(Tone.Info, "i", Lang.Get("MP/Toast/LobbyClosed"));
		default:
			if (IsConnectionLoss(reason))
			{
				return ToastOf(Tone.Bad, "×", Lang.Get("MP/Toast/LostConnection", text), reason);
			}
			if (reason == "save could not be serialised")
			{
				return ToastOf(Tone.Bad, "×", Lang.Get("MP/Toast/SaveFailed", text));
			}
			if (Is(reason, "lobby creation failed"))
			{
				return ToastOf(Tone.Bad, "×", Lang.Get("MP/Toast/LobbyFailed"), reason);
			}
			if (peer.Length <= 0)
			{
				return ToastOf(Tone.Bad, "×", Lang.Get("MP/Toast/SessionEnded"), reason);
			}
			return ToastOf(Tone.Bad, "×", Lang.Get("MP/Toast/Disconnected", peer), reason);
		}
	}

	private static SessionEnd ClassifyGuest(string reason, string peer)
	{
		if (reason == "the host closed the game" || reason == "left the game")
		{
			return Silent();
		}
		string text = ((peer.Length > 0) ? peer : Lang.Get("MP/Join/TheHostSubject"));
		string text2 = ((peer.Length > 0) ? peer : Lang.Get("MP/Join/TheHost"));
		bool rejoin = true;
		switch (reason)
		{
		case "stopped from the pause menu":
		case "left while joining":
		case "content download declined":
			return ToastOf(Tone.Info, "i", Lang.Get("MP/Toast/YouLeft"));
		case "the host is restarting the session":
			return ToastOf(Tone.Info, "⟳", Lang.Get("MP/Toast/HostRestarting", text2), Lang.Get("MP/Toast/HostRestarting/Detail"));
		case "could not show the download prompt":
			return ToastOf(Tone.Bad, "×", Lang.Get("MP/Toast/PromptFailed"), Lang.Get("MP/Toast/PromptFailed/Detail"));
		case "the host ended the session":
			return PanelOf(Tone.Info, Lang.Get("MP/End/Pill/Ended"), Lang.Get("MP/End/HostEnded", text), Lang.Get("MP/End/HostEnded/Small"));
		case "the host returned to the main menu":
			return PanelOf(Tone.Info, Lang.Get("MP/End/Pill/Ended"), Lang.Get("MP/End/HostToMenu", text), Lang.Get("MP/End/HostToMenu/Small"));
		default:
		{
			if (IsConnectionLoss(reason))
			{
				return PanelOf(Tone.Bad, Lang.Get("MP/End/Pill/Lost"), Lang.Get("MP/End/Lost", text2), Lang.Get("MP/End/Lost/Small", text2), Lang.Get("MP/End/RawSteam", reason), rejoin);
			}
			if (IsSaveFailure(reason))
			{
				return PanelOf(Tone.Bad, Lang.Get("MP/End/Pill/SaveFailed"), Lang.Get("MP/End/SaveFailed", text), Lang.Get("MP/End/SaveFailed/Small"), Lang.Get("MP/End/Raw", reason), rejoin);
			}
			if (reason == "the dungeon did not sync with the host")
			{
				return PanelOf(Tone.Bad, Lang.Get("MP/End/Pill/OutOfSync"), Lang.Get("MP/End/OutOfSync", text2), Lang.Get("MP/End/OutOfSync/Small"), Lang.Get("MP/End/Raw", reason), rejoin);
			}
			int incomplete = FileTransfer.Incomplete;
			if (incomplete > 0 && reason == Lang.Get("MP/Reason/DownloadIncomplete", incomplete))
			{
				return PanelOf(Tone.Warn, Lang.Get("MP/Join/Pill/DownloadIncomplete"), Lang.Count("MP/End/Incomplete", incomplete), Lang.Get("MP/End/Incomplete/Small"), null, rejoin);
			}
			uint result;
			if (Is(reason, "could not enter the lobby: response "))
			{
				return LobbyFailure(reason, uint.TryParse(reason.Substring("could not enter the lobby: response ".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out result) ? result : 0u);
			}
			if (reason == "that lobby is not a COTL MP Steam session")
			{
				return PanelOf(Tone.Bad, Lang.Get("MP/End/Pill/NotCoop"), Lang.Get("MP/End/NotCoop"), Lang.Get("MP/End/NotCoop/Small"));
			}
			if (Is(reason, "rejected: "))
			{
				return Rejection(reason, text);
			}
			return PanelOf(Tone.Bad, Lang.Get("MP/End/Pill/Disconnected"), Lang.Get("MP/End/Generic", text2), Lang.Get("MP/End/Generic/Small"), Lang.Get("MP/End/Raw", reason), rejoin);
		}
		}
	}

	private static SessionEnd LobbyFailure(string reason, uint code)
	{
		string pill = Lang.Get("MP/End/Pill/CantJoin");
		string raw = Lang.Get("MP/End/RawSteam", reason);
		switch (code)
		{
		case 2u:
			return PanelOf(Tone.Bad, pill, Lang.Get("MP/End/LobbyGone"), Lang.Get("MP/End/FreshInvite"), raw);
		case 3u:
		case 6u:
		case 7u:
		case 9u:
		case 10u:
		case 11u:
			return PanelOf(Tone.Bad, pill, Lang.Get("MP/End/LobbyDenied"), Lang.Get("MP/End/FreshInvite"), raw);
		case 4u:
			return PanelOf(Tone.Bad, pill, Lang.Get("MP/End/LobbyFull"), Lang.Get("MP/End/LobbyFull/Small"), raw);
		default:
			return PanelOf(Tone.Bad, pill, Lang.Get("MP/End/LobbyError"), Lang.Get("MP/End/LobbyError/Small"), raw);
		}
	}

	private static SessionEnd Rejection(string reason, string subject)
	{
		RejectInfo lastReject = MpSession.LastReject;
		string text = reason.Substring("rejected: ".Length);
		string raw = Lang.Get("MP/End/Raw", text);
		if (lastReject != null && lastReject.Kind == RejectKind.HostAway)
		{
			return PanelOf(Tone.Bad, lastReject.Pill, Lang.Get("MP/End/HostAway", subject), Lang.Get("MP/End/HostAway/Small"), raw);
		}
		string pill = ((lastReject != null) ? lastReject.Pill : Lang.Get("MP/Reject/Other"));
		return PanelOf(Tone.Bad, pill, Lang.Get("MP/End/Rejected", subject), Lang.Get("MP/End/Rejected/Small"), raw);
	}
}
