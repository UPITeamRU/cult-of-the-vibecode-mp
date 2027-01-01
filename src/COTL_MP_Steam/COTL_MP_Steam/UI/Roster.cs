using System.Collections.Generic;
using System.Globalization;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using Steamworks;
using UnityEngine;

namespace COTL_MP_Steam.UI;

internal static class Roster
{
	private const string PreviewFriend = "Preview Friend";

	private const string PreviewJoiner = "Kiri";

	private const long PreviewBytes = 40055000L;

	private const int HintNameMax = 12;

	public static bool Preview
	{
		get
		{
			if (UiPreview.Active)
			{
				return !MpSession.Active;
			}
			return false;
		}
	}

	public static bool Active
	{
		get
		{
			if (!Preview)
			{
				return MpSession.Active;
			}
			return true;
		}
	}

	public static bool Connected
	{
		get
		{
			if (!Preview)
			{
				return MpSession.Connected;
			}
			return true;
		}
	}

	public static bool IsHost
	{
		get
		{
			if (!Preview)
			{
				return MpSession.IsHost;
			}
			return true;
		}
	}

	public static bool IsClient
	{
		get
		{
			if (!Preview)
			{
				return MpSession.IsClient;
			}
			return false;
		}
	}

	public static bool CanInvite
	{
		get
		{
			if (!Preview)
			{
				return MpSession.CanInvite;
			}
			return true;
		}
	}

	public static SessionState State
	{
		get
		{
			if (!Preview)
			{
				return MpSession.State;
			}
			return SessionState.Connected;
		}
	}

	public static string PeerName
	{
		get
		{
			if (!Preview)
			{
				return MpSession.PeerName;
			}
			return "Preview Friend";
		}
	}

	public static int RoundTripMs
	{
		get
		{
			if (!Preview)
			{
				return MpSession.RoundTripMs;
			}
			return 42;
		}
	}

	public static int SteamPingMs
	{
		get
		{
			if (!Preview)
			{
				return MpSession.SteamPingMs;
			}
			return 38;
		}
	}

	public static bool AnyDownload
	{
		get
		{
			if (MpSession.Connected)
			{
				if (!SaveHandoff.Sending && !SaveHandoff.Receiving && !ContentPending(sending: true))
				{
					return ContentPending(sending: false);
				}
				return true;
			}
			return false;
		}
	}

	public static Tone StateTone => State switch
	{
		SessionState.Connected => Tone.Ok, 
		SessionState.Hosting => Tone.Warn, 
		SessionState.Joining => Tone.Info, 
		_ => Tone.Neutral, 
	};

	public static bool LinkStatus(out SteamNetConnectionRealTimeStatus_t status)
	{
		if (!Preview)
		{
			return MpSession.LinkStatus(out status);
		}
		status = new SteamNetConnectionRealTimeStatus_t
		{
			m_nPing = 38,
			m_flConnectionQualityLocal = 0.99f,
			m_flConnectionQualityRemote = 0.98f,
			m_flInBytesPerSec = 49152f,
			m_flOutBytesPerSec = 1905664f
		};
		return true;
	}

	public static void Fill(List<RosterRow> rows)
	{
		rows.Clear();
		if (Preview)
		{
			FillPreview(rows);
			return;
		}
		RosterRow row = new RosterRow
		{
			Id = SteamUser.GetSteamID(),
			Name = SteamFriends.GetPersonaName(),
			Self = true,
			IsHost = MpSession.IsHost,
			PingMs = -1,
			Role = Lang.Get(MpSession.IsHost ? "MP/Hub/Role/Host" : (MpSession.IsClient ? "MP/Hub/Role/Guest" : "MP/Hub/Role/Solo"))
		};
		if (!MpSession.Active)
		{
			rows.Add(row);
			return;
		}
		bool flag = MpSession.Peer != CSteamID.Nil || MpSession.PeerName.Length > 0;
		RosterRow row2 = new RosterRow
		{
			Id = MpSession.Peer,
			Name = ((MpSession.PeerName.Length > 0) ? MpSession.PeerName : Lang.Get("MP/Join/TheHost")),
			IsHost = MpSession.IsClient,
			PingMs = (MpSession.Connected ? MpSession.NetPingMs : (-1)),
			JoinedAt = (MpSession.Connected ? MpSession.ConnectedSince : 0f)
		};
		row2.Role = (MpSession.Connected ? Lang.Get(row2.IsHost ? "MP/Hub/Role/Host" : "MP/Hub/Role/Guest") : Lang.Get("MP/Hub/Role/Connecting"));
		if (MpSession.IsHost)
		{
			Download(ref row2, sending: true);
			rows.Add(row);
			if (MpSession.Connected)
			{
				rows.Add(row2);
			}
		}
		else
		{
			Download(ref row, sending: false);
			if (flag || MpSession.State == SessionState.Joining)
			{
				rows.Add(row2);
			}
			rows.Add(row);
		}
	}

	private static void FillPreview(List<RosterRow> rows)
	{
		float realtimeSinceStartup = Time.realtimeSinceStartup;
		rows.Add(new RosterRow
		{
			Id = SteamUser.GetSteamID(),
			Name = SteamFriends.GetPersonaName(),
			Self = true,
			IsHost = true,
			PingMs = -1,
			Role = Lang.Get("MP/Hub/Role/Host")
		});
		rows.Add(new RosterRow
		{
			Id = CSteamID.Nil,
			Name = "Preview Friend",
			PingMs = 42,
			JoinedAt = realtimeSinceStartup - 720f,
			Role = Lang.Get("MP/Hub/Role/Guest")
		});
		float num = Mathf.Repeat(realtimeSinceStartup / 20f, 1f);
		long bytes = (long)(40055000f * num);
		rows.Add(new RosterRow
		{
			Id = CSteamID.Nil,
			Name = "Kiri",
			PingMs = 66,
			JoinedAt = realtimeSinceStartup - 30f,
			Role = Lang.Get("MP/Hub/Role/Guest"),
			Downloading = true,
			Progress = num,
			ProgressText = Lang.Get("MP/Hub/Download/Content", Mb(bytes), Mb(40055000L), Percent(num))
		});
	}

	public static int Downloads(List<RosterRow> rows)
	{
		int num = 0;
		foreach (RosterRow row in rows)
		{
			if (row.Downloading)
			{
				num++;
			}
		}
		return num;
	}

	private static bool ContentPending(bool sending)
	{
		if (!sending)
		{
			if (FileTransfer.TotalToReceive > 0)
			{
				return FileTransfer.TotalReceived < FileTransfer.TotalToReceive;
			}
			return false;
		}
		if (FileTransfer.TotalToSend > 0)
		{
			return FileTransfer.TotalSent < FileTransfer.TotalToSend;
		}
		return false;
	}

	private static void Download(ref RosterRow row, bool sending)
	{
		if (!MpSession.Connected)
		{
			return;
		}
		if (ContentPending(sending))
		{
			long num = (sending ? FileTransfer.TotalSent : FileTransfer.TotalReceived);
			long num2 = (sending ? FileTransfer.TotalToSend : FileTransfer.TotalToReceive);
			row.Downloading = true;
			row.Progress = Mathf.Clamp01((float)num / (float)num2);
			row.ProgressText = Lang.Get("MP/Hub/Download/Content", Mb(num), Mb(num2), Percent(row.Progress));
		}
		else if (sending ? SaveHandoff.Sending : SaveHandoff.Receiving)
		{
			row.Downloading = true;
			string text = (MpSession.IsHost ? SteamFriends.GetPersonaName() : MpSession.PeerName);
			if (!sending && SaveHandoff.IncomingBytes > 0)
			{
				row.Progress = Mathf.Clamp01((float)SaveHandoff.ReceivedBytes / (float)SaveHandoff.IncomingBytes);
				row.ProgressText = Lang.Get("MP/Hub/Download/SaveBytes", Ui.Escape(text), Mb(SaveHandoff.ReceivedBytes), Mb(SaveHandoff.IncomingBytes), Percent(row.Progress));
			}
			else
			{
				row.Progress = SaveHandoff.Progress;
				row.ProgressText = Lang.Get("MP/Hub/Download/Save", Ui.Escape(text), Percent(row.Progress));
			}
		}
	}

	public static string Mb(long bytes)
	{
		return ((float)bytes / 1048576f).ToString("0.0", CultureInfo.InvariantCulture);
	}

	public static string Percent(float fraction)
	{
		return Mathf.RoundToInt(fraction * 100f).ToString(CultureInfo.InvariantCulture) + "%";
	}

	public static Tone PingTone(int ms)
	{
		if (ms >= 0)
		{
			if (ms >= 100)
			{
				if (ms >= 200)
				{
					return Tone.Bad;
				}
				return Tone.Warn;
			}
			return Tone.Ok;
		}
		return Tone.Neutral;
	}

	public static string PingText(int ms)
	{
		if (ms >= 0)
		{
			return Lang.Get("MP/Hub/Ms", ms);
		}
		return "–";
	}

	public static string StateText()
	{
		switch (State)
		{
		case SessionState.Hosting:
			return Lang.Get("MP/Hub/State/Hosting");
		case SessionState.Joining:
			return Lang.Get("MP/Hub/State/Joining");
		case SessionState.Connected:
			if (!IsHost)
			{
				return Lang.Get("MP/Hub/State/Visiting", Ui.Escape(PeerName));
			}
			return Lang.Get("MP/Hub/State/Hosting");
		default:
			return Lang.Get("MP/Hub/State/Solo");
		}
	}

	public static string MenuHint()
	{
		switch (MpSession.State)
		{
		case SessionState.Hosting:
			return Lang.Get("MP/Hub/State/Hosting");
		case SessionState.Joining:
			return Lang.Get("MP/Hub/State/Joining");
		case SessionState.Connected:
		{
			string text = MpSession.PeerName;
			if (text.Length > 12)
			{
				text = text.Substring(0, 11) + "…";
			}
			return Lang.Get("MP/Hub/Hint/With", Ui.Escape(text));
		}
		default:
			return Lang.Get("MP/Hub/State/Solo");
		}
	}
}
