using BepInEx.Configuration;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Content;
using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.UI;

internal static class UiPreview
{
	private static readonly string[] Steps = new string[13]
	{
		"joining", "fetching", "receiving save", "loading", "downloads required", "restart required", "download incomplete", "install mod", "different versions", "mod mismatch",
		"missing a mod", "players overlay", "multiplayer hub"
	};

	private const int OverlayIndex = 11;

	private const int HubIndex = 12;

	private static int _step = -1;

	public static bool Active => _step >= 0;

	public static bool OverlayStep => _step == 11;

	public static SessionState BadgeState
	{
		get
		{
			int step = _step;
			if (step > 3)
			{
				if (step == 4)
				{
					return SessionState.Hosting;
				}
				return SessionState.Connected;
			}
			return SessionState.Joining;
		}
	}

	public static int BadgePing => _step switch
	{
		9 => 142, 
		10 => 231, 
		_ => 41, 
	};

	public static bool BadgeBusy
	{
		get
		{
			if (_step >= 5)
			{
				return _step <= 8;
			}
			return false;
		}
	}

	public static void Update()
	{
		ConfigEntry<KeyboardShortcut> uiPreviewKey = Plugin.UiPreviewKey;
		if (uiPreviewKey == null || !uiPreviewKey.Value.IsDown())
		{
			return;
		}
		if (MpSession.Active)
		{
			MpLog.Info("ui preview: not available during a session");
			return;
		}
		_step++;
		if (_step >= Steps.Length)
		{
			_step = -1;
			HandshakePanel.Hide();
			MultiplayerHub.Hide();
			MpLog.Info("ui preview: off");
			return;
		}
		if (_step == 0)
		{
			ChatBox.Preview();
			PreviewToasts();
		}
		MpLog.Info($"ui preview {_step + 1}/{Steps.Length}: {Steps[_step]}");
		Show(_step);
	}

	private static void PreviewToasts()
	{
		Toasts.Show(Tone.Ok, "+", Lang.Get("MP/Toast/PeerJoined", "Preview Friend"));
		Toasts.Show(Tone.Neutral, "!", Lang.Get("MP/Toast/PeerPinged", "Preview Friend"));
		Toasts.Show(Tone.Neutral, "★", Lang.Get("MP/Toast/Tarot", "Preview Friend", "The Moon"));
		Toasts.Show(Tone.Info, "i", Lang.Get("MP/Toast/LobbyCreated"), Lang.Get("MP/Toast/LobbyCreated/Detail"));
	}

	private static void PreviewAsk()
	{
		Toasts.Ask(Tone.Info, "@", Lang.Get("MP/Toast/DiscordAsk", "Kiri"), Lang.Get("MP/Toast/LetIn"), Lang.Get("MP/Toast/Decline"), 30f, () =>
		{
			Toasts.Show(Tone.Ok, "+", Lang.Get("MP/Toast/PeerJoined", "Kiri"));
		}, () =>
		{
			Toasts.Show(Tone.Info, "i", Lang.Get("MP/Toast/Decline"));
		});
	}

	private static void Show(int step)
	{
		switch (step)
		{
		case 0:
			HandshakePanel.ShowJoining();
			break;
		case 1:
			HandshakePanel.ShowFetching(Report(downloading: true));
			break;
		case 2:
			HandshakePanel.ShowReceivingSave(Report(downloading: false));
			break;
		case 3:
			HandshakePanel.ShowLoading();
			break;
		case 4:
			HandshakePanel.ShowDownloads(Report(downloading: false), null, HandshakePanel.Hide);
			break;
		case 5:
			HandshakePanel.ShowRestart(Report(downloading: false, restart: true));
			break;
		case 6:
			HandshakePanel.ShowIncomplete(Report(downloading: false, restart: false, 2));
			break;
		case 7:
			HandshakePanel.ShowInstall(Report(downloading: false, restart: false, 0, install: true));
			break;
		case 8:
			HandshakePanel.ShowReject(new RejectInfo
			{
				Structured = true,
				Kind = RejectKind.Version,
				HostPluginVersion = "9.9.9",
				HostProtocol = 99,
				HostGameVersion = Application.version
			});
			break;
		case 9:
			HandshakePanel.ShowReject(ModReject());
			break;
		case 10:
			HandshakePanel.ShowReject(KeysReject());
			break;
		case 11:
			HandshakePanel.Hide();
			PreviewAsk();
			break;
		case 12:
			MultiplayerHub.Show(null, null);
			break;
		}
	}

	private static RejectInfo ModReject()
	{
		return new RejectInfo
		{
			Structured = true,
			Kind = RejectKind.Mods,
			ModRows = 
			{
				new ModParity.Row
				{
					Guid = "preview.tarots",
					Name = "SuperchargedTarots",
					Status = ModParity.ModStatus.Differs,
					Yours = new ModParity.ModEntry
					{
						Name = "SuperchargedTarots",
						Version = "1.2.0",
						Hash = "a91f03c2aa"
					},
					Host = new ModParity.ModEntry
					{
						Name = "SuperchargedTarots",
						Version = "1.2.0",
						Hash = "7be4d110bb"
					}
				},
				new ModParity.Row
				{
					Guid = "preview.bossskins",
					Name = "BossSkins",
					Status = ModParity.ModStatus.MissingHere,
					Host = new ModParity.ModEntry
					{
						Name = "BossSkins",
						Version = "0.3.1",
						Hash = "c40e77aacc"
					}
				},
				new ModParity.Row
				{
					Guid = "preview.crisis",
					Name = "NoExistentialCrisis",
					Status = ModParity.ModStatus.MissingOnHost,
					Yours = new ModParity.ModEntry
					{
						Name = "NoExistentialCrisis",
						Version = "1.0.0",
						Hash = "5d0b2e19dd"
					}
				}
			}
		};
	}

	private static RejectInfo KeysReject()
	{
		RejectInfo rejectInfo = new RejectInfo
		{
			Structured = true,
			Kind = RejectKind.ApiKeys
		};
		ApiParity.MissingGroup missingGroup = new ApiParity.MissingGroup
		{
			Guid = "preview.tarots",
			Name = "SuperchargedTarots"
		};
		missingGroup.Keys.Add("preview.tarots:card_1");
		rejectInfo.MissingGroups.Add(missingGroup);
		rejectInfo.MissingKeys.AddRange(missingGroup.Keys);
		return rejectInfo;
	}

	private static ContentReport Report(bool downloading, bool restart = false, int incomplete = 0, bool install = false)
	{
		ContentReport contentReport = new ContentReport();
		contentReport.Rows.Add(new ContentRow
		{
			Folder = "Host's world (base, hub, progress)",
			Category = "World",
			IsWorld = true,
			Files = 1,
			Missing = 1,
			MissingBytes = 6400000L,
			Status = ContentRowStatus.World
		});
		contentReport.Rows.Add(new ContentRow
		{
			Folder = "CultTweaker/Hats",
			Category = "Skins",
			HostItems = 14,
			Files = 14,
			Missing = 3,
			MissingItems = 3,
			MissingBytes = 2100000L,
			NeedsRestart = restart,
			Received = (downloading ? 1 : 0),
			Status = ((!downloading) ? ContentRowStatus.Download : ContentRowStatus.Downloading)
		});
		contentReport.Rows.Add(new ContentRow
		{
			Folder = "CultTweaker/Decorations",
			Category = "Structures",
			HostItems = 6,
			Files = 6,
			Status = ContentRowStatus.Match
		});
		contentReport.ItemsAffected = 3;
		contentReport.FilesMissing = 4;
		contentReport.BytesMissing = 8500000L;
		contentReport.AffectedItems.AddRange(new string[3] { "Witch Hat", "Crown of Thorns", "Party Hat" });
		contentReport.WorldFiles = 1;
		contentReport.WorldBytes = 6400000L;
		if (restart)
		{
			contentReport.RestartNeeded = true;
			contentReport.RestartFolders.Add("CultTweaker/Hats");
		}
		if (install)
		{
			contentReport.InstallOwners.Add("CultTweaker");
			contentReport.InstallItems.Add("Witch Hat");
			contentReport.InstallFiles = 3;
		}
		contentReport.Downloading = downloading;
		contentReport.FilesExpected = 4;
		contentReport.BytesExpected = 8500000L;
		contentReport.FilesReceived = (downloading ? 2 : (4 - incomplete));
		contentReport.BytesReceived = (downloading ? 3900000 : 8500000);
		contentReport.Finished = !downloading;
		contentReport.Incomplete = incomplete;
		return contentReport;
	}
}
