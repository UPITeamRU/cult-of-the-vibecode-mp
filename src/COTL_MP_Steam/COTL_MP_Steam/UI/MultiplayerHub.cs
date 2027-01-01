using System;
using System.Collections.Generic;
using System.Globalization;
using COTL_MP_Steam.Net;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using Steamworks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal static class MultiplayerHub
{
	private enum Page
	{
		Players,
		Connection,
		Settings,
		Switches
	}

	private const int LayerOffset = 45;

	private const float Width = 900f;

	private const float Pad = 22f;

	private const float Inner = 856f;

	private const float TabsHeight = 48f;

	private const float FooterHeight = 76f;

	private const float PlayerRow = 62f;

	private const float DownloadRow = 76f;

	private const float AvatarSize = 38f;

	private const float GroupTitle = 40f;

	private const float SettingRow = 58f;

	private const float SwitchRow = 54f;

	private const float DetailRow = 28f;

	private const float MenuItem = 38f;

	private const float MenuWidth = 230f;

	private const int RowsShown = 5;

	private const int ReportLogLines = 200;

	private const float RefreshSeconds = 1f;

	private const float CopiedSeconds = 1.5f;

	private const string More = "⋯";

	private static readonly int[] SendRates = new int[7] { 256, 512, 1024, 2048, 4096, 8192, 16384 };

	private static readonly object Owner = new object();

	private static readonly List<RosterRow> Rows = new List<RosterRow>();

	private static readonly List<Action> Live = new List<Action>();

	private static RectTransform _layer;

	private static RectTransform _panel;

	private static RectTransform _body;

	private static Page _page;

	private static CanvasGroup _menu;

	private static bool _fromMenu;

	private static string _sessionSettings;

	private static int _sendRate;

	private static CanvasGroup _restore;

	private static Action _closeMenu;

	private static ulong _rowMenu;

	private static Action _popup;

	private static string _signature;

	private static float _nextRefresh;

	private static int _closedFrame = -1;

	private static TextLink _copy;

	private static float _copiedUntil;

	public static bool Showing => _panel != null;

	public static bool BlocksPauseMenu
	{
		get
		{
			if (!Showing)
			{
				return Time.frameCount == _closedFrame;
			}
			return true;
		}
	}

	private static bool GuestView => Roster.IsClient;

	private static string HostName
	{
		get
		{
			if (!Roster.IsClient)
			{
				return Ui.Escape(SteamFriends.GetPersonaName());
			}
			return Ui.Escape(Roster.PeerName);
		}
	}

	public static void Show(CanvasGroup menu, Action closeMenu)
	{
		try
		{
			_menu = menu;
			_fromMenu = menu != null;
			_restore = null;
			_closeMenu = closeMenu;
			if (_menu != null)
			{
				_menu.interactable = false;
			}
			_page = Page.Players;
			_rowMenu = 0uL;
			_sessionSettings = SessionSettings();
			_sendRate = Plugin.NetworkSendRateKB.Value;
			InputLock.Hold(Owner);
			Build();
		}
		catch (Exception ex)
		{
			MpLog.Error("could not show the multiplayer hub: " + ex);
			Close();
		}
	}

	public static void Hide()
	{
		bool showing = Showing;
		Action closeMenu = _closeMenu;
		Close();
		if (showing)
		{
			PromptRestart(closeMenu);
		}
	}

	private static string SessionSettings()
	{
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.Append(Features.SharedRewardsEntry != null && Features.SharedRewardsEntry.Value);
		foreach (var item in Features.All())
		{
			ConfigEntry<bool> configEntry = Features.Entry(item.feature);
			stringBuilder.Append('|').Append(configEntry?.Value ?? true);
		}
		return stringBuilder.ToString();
	}

	private static void PromptRestart(Action closeMenu)
	{
		if (Roster.Preview)
		{
			return;
		}
		if (Plugin.NetworkSendRateKB.Value != _sendRate && MpSession.Active)
		{
			MpSession.ApplySendRate();
		}
		if (!MpSession.Connected || !MpSession.IsHost || SessionSettings() == _sessionSettings)
		{
			return;
		}
		if (!MpSession.CanRestart)
		{
			Toasts.Show(Tone.Info, "i", Lang.Get("MP/Hub/Restart/Later"), Lang.Get("MP/Hub/Restart/Later/Detail"));
			return;
		}
		Toasts.Ask(Tone.Info, "⟳", Lang.Get("MP/Hub/Restart/Ask", Ui.Escape(MpSession.PeerName)), Lang.Get("MP/Hub/Restart/Yes"), Lang.Get("MP/Hub/Restart/No"), 30f, () =>
		{
			closeMenu?.Invoke();
			MpSession.RestartSession();
		}, null);
	}

	private static void Close()
	{
		if (_panel != null)
		{
			UnityEngine.Object.Destroy(_panel.gameObject);
		}
		_panel = null;
		_body = null;
		Live.Clear();
		_copy = null;
		_copiedUntil = 0f;
		_popup = null;
		if (_layer != null)
		{
			_layer.gameObject.SetActive(value: false);
		}
		InputLock.Release(Owner);
		_restore = _menu;
		_menu = null;
		_closeMenu = null;
		_closedFrame = Time.frameCount;
	}

	private static void LeaveMenu()
	{
		Action closeMenu = _closeMenu;
		CanvasGroup menu = _menu;
		Close();
		_restore = null;
		if (menu != null)
		{
			menu.interactable = true;
		}
		closeMenu?.Invoke();
	}

	internal static void Tick()
	{
		if (_restore != null && Time.frameCount > _closedFrame)
		{
			_restore.interactable = true;
			_restore = null;
		}
		if (_panel == null)
		{
			return;
		}
		if (_fromMenu && _menu == null)
		{
			Hide();
			return;
		}
		if (_fromMenu && _menu.interactable)
		{
			_menu.interactable = false;
		}
		InputLock.Reassert();
		if (_copiedUntil > 0f && Time.realtimeSinceStartup >= _copiedUntil)
		{
			_copiedUntil = 0f;
			_copy?.SetLabel(Lang.Get("MP/Join/CopyReport"));
		}
		if (Input.GetKeyDown(KeyCode.Escape))
		{
			if (_rowMenu != 0L)
			{
				_rowMenu = 0uL;
				Build();
			}
			else if (_page == Page.Switches)
			{
				Open(Page.Settings);
			}
			else
			{
				Hide();
			}
		}
		else
		{
			if (Time.realtimeSinceStartup < _nextRefresh)
			{
				return;
			}
			_nextRefresh = Time.realtimeSinceStartup + 1f;
			Roster.Fill(Rows);
			if (!(Signature() != _signature))
			{
				foreach (Action item in Live)
				{
					item();
				}
				return;
			}
			Build();
		}
	}

	private static void Open(Page page)
	{
		_page = page;
		_rowMenu = 0uL;
		Build();
	}

	private static string Signature()
	{
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.Append(_page).Append('|').Append(Roster.State)
			.Append('|')
			.Append(MpSession.Role)
			.Append('|')
			.Append(Roster.CanInvite)
			.Append('|')
			.Append(_rowMenu)
			.Append('|')
			.Append(TimeScaleSync.SharedPause);
		foreach (RosterRow row in Rows)
		{
			stringBuilder.Append('|').Append(row.Id.m_SteamID).Append(row.Downloading)
				.Append(row.Role);
		}
		return stringBuilder.ToString();
	}

	private static void EnsureLayer()
	{
		if (_layer == null)
		{
			_layer = ModCanvas.CreateLayer("MultiplayerHub", 45, interactive: true);
			Ui.Stretch(Ui.Solid(_layer, "Dim", Palette.Dim, null, raycast: true).rectTransform);
		}
		if (!_layer.gameObject.activeSelf)
		{
			_layer.gameObject.SetActive(value: true);
		}
	}

	private static void Build()
	{
		EnsureLayer();
		if (_panel != null)
		{
			UnityEngine.Object.Destroy(_panel.gameObject);
		}
		Live.Clear();
		_copy = null;
		_popup = null;
		Roster.Fill(Rows);
		Plate plate = Plate.Create(_layer, "Panel", Palette.Plate, 14, raycast: true, Elevation.High, clip: false, edge: true);
		_panel = plate.Rect;
		_body = plate.Content;
		Ui.Place(_panel, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(900f, 200f));
		float y = BuildHeader();
		y = BuildTabs(y);
		y = BuildFooter(_page switch
		{
			Page.Connection => BuildConnection(y), 
			Page.Settings => BuildSettings(y), 
			Page.Switches => BuildSwitches(y), 
			_ => BuildPlayers(y), 
		});
		_panel.sizeDelta = new Vector2(900f, y);
		_popup?.Invoke();
		_signature = Signature();
		_nextRefresh = Time.realtimeSinceStartup + 1f;
		foreach (Action item in Live)
		{
			item();
		}
	}

	private static float BuildHeader()
	{
		RectTransform rectTransform = Ui.Node(_body, "Header");
		Ui.Band(rectTransform, 0f, 66f);
		Ui.Backdrop(rectTransform, "Fill", Palette.HeadBg);
		TextLink textLink = TextLink.Create(rectTransform, "Esc", Lang.Get("MP/Hub/Esc"), Hide);
		Ui.Place(textLink.Rect, new Vector2(1f, 0.5f), new Vector2(-22f, 0f));
		Pill pill = Pill.Create(rectTransform, "Pill", Roster.StateTone, Roster.StateText());
		Ui.Place(pill.Rect, new Vector2(1f, 0.5f), new Vector2(-22f - textLink.Width - 14f, 0f));
		Ui.TopLeft(Ui.Heading(rectTransform, "Title", Lang.Get("MP/Hub/Title"), 28f, Palette.Heading).rectTransform, 22f, 0f, 856f - pill.Width - textLink.Width - 30f, 66f);
		return 66f;
	}

	private static float BuildTabs(float y)
	{
		RectTransform rectTransform = Ui.Node(_body, "Tabs");
		Ui.Band(rectTransform, y, 48f);
		Ui.Rule(rectTransform, "Rule", Palette.Rule);
		string text = (Roster.Active ? Lang.Get("MP/Hub/Tab/PlayersCount", Rows.Count) : Lang.Get("MP/Hub/Tab/Players"));
		float x = 10f;
		x = Tab(rectTransform, x, text, Page.Players, _page == Page.Players);
		x = Tab(rectTransform, x, Lang.Get("MP/Hub/Tab/Connection"), Page.Connection, _page == Page.Connection);
		RectTransform parent = rectTransform;
		float x2 = x;
		string text2 = Lang.Get("MP/Hub/Tab/Settings");
		Page page = _page;
		bool active = (uint)(page - 2) <= 1u;
		Tab(parent, x2, text2, Page.Settings, active);
		return y + 48f;
	}

	private static float Tab(RectTransform parent, float x, string text, Page page, bool active)
	{
		TextMeshProUGUI label = Ui.Text(parent, "Tab", text, 17f, active ? Palette.TextEmph : Palette.Muted, TextAlignmentOptions.Center);
		label.overflowMode = TextOverflowModes.Overflow;
		if (active)
		{
			Ui.UseHeadingFont(label);
		}
		float num = Mathf.Ceil(Ui.Measure(label, text).x) + 24f;
		Ui.TopLeft(label.rectTransform, x, 0f, num, 48f);
		if (active)
		{
			Ui.TopLeft(Ui.Solid(parent, "Underline", Palette.Accent).rectTransform, x + 12f, 45f, num - 24f, 3f);
		}
		else
		{
			label.raycastTarget = true;
			Button button = label.gameObject.AddComponent<Button>();
			button.transition = Selectable.Transition.None;
			button.navigation = new Navigation
			{
				mode = Navigation.Mode.None
			};
			button.targetGraphic = label;
			button.onClick.AddListener(() =>
			{
				Open(page);
			});
			label.gameObject.AddComponent<HoverRelay>().Changed = (bool hover) =>
			{
				label.color = (hover ? Palette.Text : Palette.Muted);
			};
		}
		return x + num + 4f;
	}

	private static float BuildPlayers(float y)
	{
		y += 8f;
		int num = Mathf.Min(Rows.Count, 5);
		for (int i = 0; i < num; i++)
		{
			y = BuildPlayer(y, i);
		}
		if (Rows.Count > num)
		{
			Ui.TopLeft(Ui.Text(_body, "More", Lang.Get("MP/Hub/MorePlayers", Rows.Count - num), 16f, Palette.Muted).rectTransform, 30f, y, 856f, 30f);
			y += 30f;
		}
		if (!Roster.Active)
		{
			return BuildSolo(y);
		}
		if (Roster.CanInvite)
		{
			y = BuildInvite(y);
		}
		return BuildSessionChips(y);
	}

	private static float BuildPlayer(float y, int index)
	{
		RosterRow row = Rows[index];
		float num = (row.Downloading ? 76f : 62f);
		RectTransform rectTransform = Ui.Node(_body, "Player");
		Ui.TopLeft(rectTransform, 22f, y, 856f, num);
		Ui.Rule(rectTransform, "Rule", Palette.RowRule);
		Plate plate = Plate.Create(rectTransform, "Avatar", Palette.Tint2, Mathf.RoundToInt(19f), raycast: false, Elevation.Flat, clip: true);
		Ui.TopLeft(plate.Rect, 8f, 12f, 38f, 38f);
		RawImage image = Ui.Node(plate.Content, "Image").gameObject.AddComponent<RawImage>();
		image.raycastTarget = false;
		Ui.Stretch(image.rectTransform);
		CSteamID id = row.Id;
		Avatar();
		Live.Add(Avatar);
		float num2 = (row.Self ? 0f : 150f);
		string text = Ui.Colour(Ui.Escape(row.Name), Palette.TextEmph) + (row.Self ? (" " + Ui.Colour(Lang.Get("MP/Hub/You"), Palette.Muted)) : "");
		Ui.TopLeft(Ui.Text(rectTransform, "Name", text, 19f, Palette.TextEmph, TextAlignmentOptions.MidlineLeft, wrap: false, rich: true).rectTransform, 60f, 5f, 796f - num2, 30f);
		TextMeshProUGUI sub = Ui.Text(rectTransform, "Sub", "", 15f, Palette.Muted, TextAlignmentOptions.MidlineLeft, wrap: false, rich: true);
		Ui.TopLeft(sub.rectTransform, 60f, 34f, 796f - num2, 22f);
		float joinedAt = row.JoinedAt;
		string role = row.Role;
		bool self = row.Self;
		bool isHost = row.IsHost;
		Live.Add(Sub);
		if (row.Downloading)
		{
			ProgressBar bar = ProgressBar.Create(rectTransform, "Bar", Palette.Accent);
			Ui.TopLeft(bar.Rect, 60f, 60f, 796f - num2, 8f);
			Live.Add(() =>
			{
				if (!(bar.Rect == null) && index < Rows.Count && Rows[index].Downloading)
				{
					bar.Value = Rows[index].Progress;
					SetText(sub, Rows[index].ProgressText);
				}
			});
		}
		if (!row.Self)
		{
			TextMeshProUGUI ping = Ui.Text(rectTransform, "Ping", "", 16f, Palette.Text, TextAlignmentOptions.MidlineRight);
			Ui.TopLeft(ping.rectTransform, 706f, 0f, 92f, 62f);
			Live.Add(() =>
			{
				if (!(ping == null) && index < Rows.Count)
				{
					int pingMs = Rows[index].PingMs;
					SetText(ping, (pingMs < 0 && !Roster.Connected) ? Lang.Get("MP/Hub/Ellipsis") : Roster.PingText(pingMs));
					ping.color = Palette.StatusOf(Roster.PingTone(pingMs));
				}
			});
			if (row.Id != CSteamID.Nil)
			{
				ulong key = row.Id.m_SteamID;
				Ui.Place(ModButton.Create(rectTransform, "More", "⋯", ButtonStyle.Secondary, () =>
				{
					_rowMenu = ((_rowMenu == key) ? 0 : key);
					Build();
				}).Rect, new Vector2(1f, 1f), new Vector2(-6f, -9f));
				if (_rowMenu == key)
				{
					float menuY = y + 62f - 6f;
					_popup = () =>
					{
						BuildRowMenu(menuY, row.Id);
					};
				}
			}
		}
		else if (row.IsHost && Roster.Active)
		{
			Ui.Place(Pill.Create(rectTransform, "Host", Tone.Warn, Lang.Get("MP/Hub/HostTag")).Rect, new Vector2(1f, 0.5f), new Vector2(-8f, 0f));
		}
		return y + num;
		void Avatar()
		{
			if (!(image == null) && !(image.texture != null))
			{
				Texture2D texture2D = SteamAvatars.Get(id);
				image.texture = texture2D;
				image.color = ((texture2D != null) ? Color.white : Color.clear);
			}
		}
		void Sub()
		{
			if (!(sub == null))
			{
				string text2 = role;
				if (!self && !isHost && joinedAt > 0f)
				{
					text2 = Lang.Get("MP/Hub/Joined", role, Ago(Time.realtimeSinceStartup - joinedAt));
				}
				SetText(sub, text2);
			}
		}
	}

	private static void BuildRowMenu(float y, CSteamID id)
	{
		bool flag = ChatBox.Muted.Contains(id.m_SteamID);
		List<(string, Action)> list = new List<(string, Action)>
		{
			(Lang.Get("MP/Hub/Menu/Profile"), () =>
			{
				SteamFriends.ActivateGameOverlayToUser("steamid", id);
			}),
			(Lang.Get(flag ? "MP/Hub/Menu/Unmute" : "MP/Hub/Menu/Mute"), () =>
			{
				if (!ChatBox.Muted.Remove(id.m_SteamID))
				{
					ChatBox.Muted.Add(id.m_SteamID);
				}
			})
		};
		Plate plate = Plate.Create(_body, "RowMenu", Palette.Surface2, 8, raycast: true, Elevation.High);
		Ui.TopLeft(plate.Rect, 642f, y, 230f, (float)list.Count * 38f + 8f);
		for (int num = 0; num < list.Count; num++)
		{
			(string, Action) tuple = list[num];
			string item = tuple.Item1;
			Action action = tuple.Item2;
			Plate item2 = Plate.Create(plate.Content, "Item", Color.clear, 6, raycast: true);
			Ui.TopLeft(item2.Rect, 4f, 4f + (float)num * 38f, 222f, 38f);
			Ui.Stretch(Ui.Text(item2.Rect, "Label", item, 16f, Palette.Text).rectTransform, 12f, 0f, 12f);
			Button button = item2.Rect.gameObject.AddComponent<Button>();
			button.transition = Selectable.Transition.None;
			button.navigation = new Navigation
			{
				mode = Navigation.Mode.None
			};
			button.targetGraphic = item2.Fill;
			button.onClick.AddListener(() =>
			{
				action();
				_rowMenu = 0uL;
				Build();
			});
			item2.Rect.gameObject.AddComponent<HoverRelay>().Changed = (bool hover) =>
			{
				item2.SetFill(hover ? Palette.Tint2 : Color.clear);
			};
		}
	}

	private static float BuildInvite(float y)
	{
		Plate node = Plate.Create(_body, "Invite", Color.clear, 8, raycast: true);
		Ui.TopLeft(node.Rect, 22f, y + 4f, 856f, 52f);
		Ui.TopLeft(Ui.Text(node.Rect, "Label", Lang.Get("MP/Hub/Invite"), 19f, Palette.Accent).rectTransform, 60f, 4f, 360f, 26f);
		Ui.TopLeft(Ui.Text(node.Rect, "Sub", Lang.Get("MP/Hub/InviteSub"), 15f, Palette.Muted).rectTransform, 60f, 28f, 360f, 20f);
		Ui.TopLeft(Ui.Text(node.Rect, "Plus", "+", 26f, Palette.Accent, TextAlignmentOptions.Center).rectTransform, 8f, 7f, 38f, 38f);
		Button button = node.Rect.gameObject.AddComponent<Button>();
		button.transition = Selectable.Transition.None;
		button.navigation = new Navigation
		{
			mode = Navigation.Mode.None
		};
		button.targetGraphic = node.Fill;
		button.onClick.AddListener(() =>
		{
			if (!Roster.Preview)
			{
				MpSession.Invite();
			}
		});
		node.Rect.gameObject.AddComponent<HoverRelay>().Changed = (bool hover) =>
		{
			node.SetFill(hover ? Palette.Tint1 : Color.clear);
		};
		return y + 60f;
	}

	private static float BuildSessionChips(float y)
	{
		if (GuestView && !Roster.Connected)
		{
			return y + 8f;
		}
		y += 14f;
		string text = (GuestView ? Lang.Get("MP/Hub/Session/Theirs", HostName) : Lang.Get("MP/Hub/Session/Yours"));
		Ui.TopLeft(Ui.Text(_body, "SessionTitle", text, 13.5f, Palette.Muted).rectTransform, 22f, y, 856f, 20f);
		y += 24f;
		bool connected = Roster.Connected;
		bool flag = (connected ? Features.SharedRewards : (Features.SharedRewardsEntry != null && Features.SharedRewardsEntry.Value));
		int num = (connected ? Features.OffThisSession() : Features.OffInConfig());
		RectTransform rectTransform = Ui.Node(_body, "Chips");
		Ui.Place(rectTransform, new Vector2(0f, 1f), new Vector2(22f, 0f - y));
		Ui.HStack(rectTransform, 8f, TextAnchor.MiddleLeft);
		ContentSizeFitter contentSizeFitter = rectTransform.gameObject.AddComponent<ContentSizeFitter>();
		contentSizeFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
		contentSizeFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
		bool sharedPause = TimeScaleSync.SharedPause;
		SessionChip(rectTransform, "Rewards", "MP/Hub/Chip/Rewards", Lang.Get(flag ? "MP/Hub/Chip/Shared" : "MP/Hub/Chip/PerPlayer"), flag ? Tone.Ok : Tone.Neutral, () =>
		{
			Open(Page.Settings);
		});
		SessionChip(rectTransform, "Sync", "MP/Hub/Chip/Sync", (num == 0) ? Lang.Get("MP/Hub/Chip/AllOn") : Lang.Get("MP/Hub/Chip/SomeOff", num), (num != 0) ? Tone.Warn : Tone.Ok, () =>
		{
			Open(Page.Switches);
		});
		SessionChip(rectTransform, "Pause", "MP/Hub/Chip/Pause", Lang.Get(sharedPause ? "MP/Hub/On" : "MP/Hub/Off"), sharedPause ? Tone.Info : Tone.Neutral, Roster.Connected ? ((Action)(() =>
		{
			if (!Roster.Preview)
			{
				TimeScaleSync.SetSharedPause(!TimeScaleSync.SharedPause);
			}
			Build();
		})) : null);
		if (!GuestView && !string.IsNullOrEmpty(Plugin.DiscordApplicationId?.Value))
		{
			SessionChip(rectTransform, "Discord", "MP/Hub/Chip/Discord", Lang.Get("MP/Hub/Chip/DiscordShowing"), Tone.Info, null);
		}
		return y + 32f + 14f;
	}

	private static void SessionChip(RectTransform parent, string name, string key, string value, Tone tone, Action onClick)
	{
		Color colour = ((tone == Tone.Neutral) ? Palette.TextEmph : Palette.StatusOf(tone));
		string text = Ui.Colour(Lang.Get(key), Palette.Muted) + " " + Ui.Colour(value, colour);
		if (onClick != null)
		{
			text = text + " " + Ui.Colour("›", Palette.Muted);
		}
		Chip chip = Chip.Create(parent, name, text, Tone.Neutral);
		Color normal = ((tone == Tone.Neutral) ? Palette.Tint1 : Palette.FillOf(tone));
		chip.Paint(normal);
		if (onClick == null)
		{
			return;
		}
		Image image = chip.Rect.Find("Fill")?.GetComponent<Image>();
		if (!(image == null))
		{
			image.raycastTarget = true;
			Button button = chip.Rect.gameObject.AddComponent<Button>();
			button.transition = Selectable.Transition.None;
			button.navigation = new Navigation
			{
				mode = Navigation.Mode.None
			};
			button.targetGraphic = image;
			button.onClick.AddListener(() =>
			{
				onClick();
			});
			Color hover = ((tone == Tone.Neutral) ? Palette.Tint2 : Palette.WithAlpha(normal, Mathf.Min(1f, normal.a + 0.1f)));
			chip.Rect.gameObject.AddComponent<HoverRelay>().Changed = (bool on) =>
			{
				chip.Paint(on ? hover : normal);
			};
		}
	}

	private static float BuildSolo(float y)
	{
		y += 18f;
		bool flag = Slots.InPlayableScene && MpSession.HostAtBase;
		ModButton modButton = ModButton.Create(_body, "Host", Lang.Get("MP/Hub/HostButton"), ButtonStyle.Primary, () =>
		{
			MpSession.Host(inviteWhenReady: true);
			Build();
		});
		modButton.Interactable = flag;
		Ui.Place(modButton.Rect, new Vector2(0f, 1f), new Vector2(22f, 0f - y));
		y += 56f;
		string text = (flag ? Lang.Get("MP/Hub/SoloText") : Lang.Get(Slots.InPlayableScene ? "MP/Hub/SoloAtBase" : "MP/Hub/SoloLoadSave"));
		TextMeshProUGUI textMeshProUGUI = Ui.Text(_body, "Explain", text, 16f, Palette.TextSoft, TextAlignmentOptions.TopLeft, wrap: true);
		float num = Mathf.Ceil(Ui.MeasureHeight(textMeshProUGUI, text, 856f));
		Ui.TopLeft(textMeshProUGUI.rectTransform, 22f, y, 856f, num);
		return y + num + 18f;
	}

	private static float BuildConnection(float y)
	{
		y += 12f;
		if (!Roster.Connected)
		{
			Ui.TopLeft(Ui.Text(_body, "None", Lang.Get("MP/Hub/Link/None"), 19f, Palette.TextSoft, TextAlignmentOptions.TopLeft, wrap: true).rectTransform, 22f, y, 856f, 28f);
			return BuildBuilds(y + 40f);
		}
		y = GroupHeading(y, Lang.Get("MP/Hub/Link/Title"), Lang.Get(GuestView ? "MP/Hub/Link/GuestNote" : "MP/Hub/Link/HostNote"));
		TableColumn[] columns = new TableColumn[5]
		{
			new TableColumn(Lang.Get("MP/Hub/Link/Player"), 0.3f),
			new TableColumn(Lang.Get("MP/Hub/Link/RoundTrip"), 0.16f, right: true),
			new TableColumn(Lang.Get("MP/Hub/Link/Relay"), 0.14f, right: true),
			new TableColumn(Lang.Get("MP/Hub/Link/Delivered"), 0.16f, right: true),
			new TableColumn(Lang.Get("MP/Hub/Link/InOut"), 0.24f, right: true)
		};
		RectTransform rectTransform = Ui.Node(_body, "Links");
		Ui.TopLeft(rectTransform, 22f, y, 856f, 0f);
		Table table = Table.Create(rectTransform, "Table", 856f, columns, 4);
		table.SetRows(new List<TableRow> { LinkRow() });
		Live.Add(() =>
		{
			if (table.Rect != null)
			{
				table.UpdateRow(0, LinkRow());
			}
		});
		y += table.Height + 16f;
		(string, Func<string>)[] array = new (string, Func<string>)[4]
		{
			(Lang.Get("MP/Hub/Link/RoundTrip"), () => Roster.PingText(Roster.RoundTripMs)),
			(Lang.Get("MP/Hub/Link/Packets"), PacketsText),
			(Lang.Get("MP/Hub/Link/Transfers"), TransfersText),
			(Lang.Get("MP/Hub/Link/Upload"), UploadText)
		};
		Ui.TopLeft(Ui.Text(_body, "Selected", Lang.Get("MP/Hub/Link/Selected", Ui.Escape(Roster.PeerName)), 13.5f, Palette.Muted).rectTransform, 22f, y, 856f, 20f);
		y += 22f;
		(string, Func<string>)[] array2 = array;
		for (int num = 0; num < array2.Length; num++)
		{
			(string, Func<string>) tuple = array2[num];
			string item = tuple.Item1;
			Func<string> item2 = tuple.Item2;
			y = DetailLine(y, item, item2);
		}
		return BuildBuilds(y + 12f);
	}

	private static float DetailLine(float y, string label, Func<string> value)
	{
		Ui.TopLeft(Ui.Text(_body, "Label", label, 16f, Palette.Muted).rectTransform, 22f, y, 240f, 28f);
		TextMeshProUGUI text = Ui.Text(_body, "Value", "", 16f, Palette.Text, TextAlignmentOptions.MidlineLeft, wrap: false, rich: true);
		Ui.TopLeft(text.rectTransform, 262f, y, 616f, 28f);
		Live.Add(() =>
		{
			if (text != null)
			{
				SetText(text, value());
			}
		});
		return y + 28f;
	}

	private static TableRow LinkRow()
	{
		string text = "–";
		string text2 = "–";
		if (Roster.LinkStatus(out var status))
		{
			text = Roster.Percent(Mathf.Clamp01(status.m_flConnectionQualityRemote));
			text2 = Lang.Get("MP/Hub/Link/Rates", Kb(status.m_flInBytesPerSec), Kb(status.m_flOutBytesPerSec));
		}
		return new TableRow(RowStyle.Normal, new string[5]
		{
			"<b>" + Ui.Escape(Roster.PeerName) + "</b>",
			Roster.PingText(Roster.RoundTripMs),
			Roster.PingText(Roster.SteamPingMs),
			text,
			text2
		});
	}

	private static string PacketsText()
	{
		if (!Roster.LinkStatus(out var status))
		{
			return "–";
		}
		return Lang.Get("MP/Hub/Link/PacketsValue", Roster.Percent(Mathf.Clamp01(status.m_flConnectionQualityLocal)), Roster.Percent(Mathf.Clamp01(status.m_flConnectionQualityRemote)), Ui.Escape(Roster.PeerName));
	}

	private static string TransfersText()
	{
		foreach (RosterRow row in Rows)
		{
			if (row.Downloading)
			{
				return row.ProgressText;
			}
		}
		return Lang.Get("MP/Hub/Link/NoTransfers");
	}

	private static string UploadText()
	{
		if (!Roster.LinkStatus(out var status))
		{
			return "–";
		}
		return Lang.Get("MP/Hub/Link/UploadValue", Kb(status.m_flOutBytesPerSec), Plugin.NetworkSendRateKB.Value);
	}

	private static string Kb(float bytesPerSecond)
	{
		return Mathf.RoundToInt(bytesPerSecond / 1024f).ToString(CultureInfo.InvariantCulture);
	}

	private static float BuildBuilds(float y)
	{
		y = GroupHeading(y, Lang.Get("MP/Hub/Builds/Title"), null);
		string text = (Roster.Connected ? (" · " + Lang.Get("MP/Hub/Builds/Same")) : "");
		int count = ModParity.Local().Count;
		string text2 = (Plugin.RequireSameMods.Value ? Lang.Get("MP/Hub/Builds/ModsRequired") : Lang.Get("MP/Hub/Builds/ModsOptional"));
		(string, string)[] array = new (string, string)[3]
		{
			(Lang.Get("MP/Hub/Builds/Mod"), Lang.Get("MP/Hub/Builds/ModValue", Plugin.PluginVer, Protocol.Version) + text),
			(Lang.Get("MP/Hub/Builds/Game"), Application.version + text),
			(Lang.Get("MP/Hub/Builds/Mods"), Lang.Count("MP/Hub/Builds/ModsValue", count, text2))
		};
		for (int i = 0; i < array.Length; i++)
		{
			(string, string) tuple = array[i];
			string item = tuple.Item1;
			string value = tuple.Item2;
			y = DetailLine(y, item, () => value);
		}
		return y + 10f;
	}

	private static float GroupHeading(float y, string title, string note)
	{
		string text = (string.IsNullOrEmpty(note) ? title : (title + "  " + Ui.Size(Ui.Colour(note, Palette.Muted), 13.5f)));
		TextMeshProUGUI textMeshProUGUI = Ui.Heading(_body, "Group", text, 19f, Palette.Heading);
		textMeshProUGUI.richText = true;
		Ui.TopLeft(textMeshProUGUI.rectTransform, 22f, y, 856f, 40f);
		return y + 40f;
	}

	private static float BuildSettings(float y)
	{
		y += 6f;
		string note = (GuestView ? Lang.Get("MP/Hub/Settings/SessionTheirs", HostName) : Lang.Get("MP/Hub/Settings/SessionYours"));
		y = GroupHeading(y, Lang.Get("MP/Hub/Settings/Session"), note);
		y = (GuestView ? ReadOnlySetting(y, "MP/Hub/Settings/Rewards", Features.SharedRewards) : SwitchSetting(y, "MP/Hub/Settings/Rewards", Features.SharedRewardsEntry));
		int num = Features.Count - (GuestView ? Features.OffThisSession() : Features.OffInConfig());
		y = Setting(y, "MP/Hub/Settings/Sync", Lang.Get("MP/Hub/Settings/SyncHelp", num, Features.Count), (RectTransform row) => ModButton.Create(row, "Show", Lang.Get("MP/Hub/Settings/Show", Features.Count), ButtonStyle.Secondary, () =>
		{
			Open(Page.Switches);
		}).Rect);
		y = GroupHeading(y + 4f, Lang.Get("MP/Hub/Settings/Joining"), null);
		y = SwitchSetting(y, "MP/Hub/Settings/SameMods", Plugin.RequireSameMods);
		y = SwitchSetting(y, "MP/Hub/Settings/Downloads", Plugin.ContentDownloadEnabled);
		y = SwitchSetting(y, "MP/Hub/Settings/Skin", Plugin.ContentIncludeHostSkin);
		y = GroupHeading(y + 4f, Lang.Get("MP/Hub/Settings/Network"), null);
		y = Setting(y, "MP/Hub/Settings/SendRate", null, SendRateControl);
		return y + 6f;
	}

	private static float SwitchSetting(float y, string key, ConfigEntry<bool> entry)
	{
		return Setting(y, key, null, (RectTransform row) => Switch.Create(row, "Switch", entry != null && entry.Value, (bool value) =>
		{
			if (entry != null)
			{
				entry.Value = value;
			}
		}).Rect);
	}

	private static float ReadOnlySetting(float y, string key, bool on)
	{
		return Setting(y, key, null, (RectTransform row) =>
		{
			string text = Lang.Get(on ? "MP/Hub/On" : "MP/Hub/Off");
			return Chip.Create(row, "Value", Ui.Colour(Lang.Get("MP/Hub/Settings/TheirSetting", HostName), Palette.Muted) + " " + Ui.Colour(text, Palette.TextEmph), Tone.Neutral).Rect;
		});
	}

	private static float Setting(float y, string key, string help, Func<RectTransform, RectTransform> control)
	{
		RectTransform rectTransform = Ui.Node(_body, "Setting");
		Ui.TopLeft(rectTransform, 22f, y, 856f, 58f);
		Ui.Rule(rectTransform, "Rule", Palette.RowRule);
		Ui.Place(control(rectTransform), new Vector2(1f, 0.5f), new Vector2(-4f, 0f));
		float width = 556f;
		Ui.TopLeft(Ui.Text(rectTransform, "Label", Lang.Get(key), 17f, Palette.TextEmph).rectTransform, 4f, 8f, width, 24f);
		string text = help ?? Lang.Get(key + "/Help");
		Ui.TopLeft(Ui.Text(rectTransform, "Help", text, 13.5f, Palette.Muted).rectTransform, 4f, 32f, width, 20f);
		return y + 58f;
	}

	private static RectTransform SendRateControl(RectTransform row)
	{
		RectTransform rectTransform = Ui.Node(row, "SendRate");
		rectTransform.sizeDelta = new Vector2(200f, 44f);
		TextMeshProUGUI value = Ui.Text(rectTransform, "Value", Lang.Get("MP/Hub/Settings/Rate", Plugin.NetworkSendRateKB.Value), 16f, Palette.TextEmph, TextAlignmentOptions.Center);
		Ui.Stretch(value.rectTransform, 48f, 0f, 48f);
		Ui.Place(ModButton.Create(rectTransform, "Down", "‹", ButtonStyle.Secondary, () =>
		{
			Step(-1);
		}).Rect, new Vector2(0f, 0.5f), Vector2.zero);
		Ui.Place(ModButton.Create(rectTransform, "Up", "›", ButtonStyle.Secondary, () =>
		{
			Step(1);
		}).Rect, new Vector2(1f, 0.5f), Vector2.zero);
		return rectTransform;
		void Step(int direction)
		{
			int current = Plugin.NetworkSendRateKB.Value;
			int num = Array.FindIndex(SendRates, (int rate) => rate >= current);
			if (num < 0)
			{
				num = SendRates.Length - 1;
			}
			else if (direction < 0 || SendRates[num] == current)
			{
				num += direction;
			}
			num = Mathf.Clamp(num, 0, SendRates.Length - 1);
			Plugin.NetworkSendRateKB.Value = SendRates[num];
			value.text = Lang.Get("MP/Hub/Settings/Rate", SendRates[num]);
		}
	}

	private static float BuildSwitches(float y)
	{
		TextLink textLink = TextLink.Create(_body, "Back", Lang.Get("MP/Hub/Switches/Back"), () =>
		{
			Open(Page.Settings);
		});
		textLink.Label.alignment = TextAlignmentOptions.MidlineLeft;
		Ui.Place(textLink.Rect, new Vector2(0f, 1f), new Vector2(22f, 0f - (y + 12f)));
		y += 36f;
		int num = (GuestView ? Features.OffThisSession() : Features.OffInConfig());
		string note = (GuestView ? Lang.Get("MP/Hub/Settings/SessionTheirs", HostName) : Lang.Get("MP/Hub/Switches/Count", Features.Count - num, Features.Count));
		y = GroupHeading(y, Lang.Get("MP/Hub/Switches/Title"), note);
		foreach (var item3 in Features.All())
		{
			Feature item = item3.feature;
			string item2 = item3.key;
			ConfigEntry<bool> entry = Features.Entry(item);
			RectTransform rectTransform = Ui.Node(_body, "Switch");
			Ui.TopLeft(rectTransform, 22f, y, 856f, 54f);
			Ui.Rule(rectTransform, "Rule", Palette.RowRule);
			RectTransform rect = ((!GuestView) ? Switch.Create(rectTransform, "Toggle", entry != null && entry.Value, (bool value) =>
			{
				if (entry != null)
				{
					entry.Value = value;
					Build();
				}
			}).Rect : Chip.Create(rectTransform, "Value", Ui.Colour(Lang.Get(Features.On(item) ? "MP/Hub/On" : "MP/Hub/Off"), Palette.TextEmph), Tone.Neutral).Rect);
			Ui.Place(rect, new Vector2(1f, 0.5f), new Vector2(-4f, 0f));
			Ui.TopLeft(Ui.Text(rectTransform, "Label", Lang.Get("MP/Hub/Sync/" + item2), 17f, Palette.TextEmph).rectTransform, 4f, 6f, 736f, 24f);
			Ui.TopLeft(Ui.Text(rectTransform, "Help", Lang.Get("MP/Hub/Sync/" + item2 + "/Off"), 13.5f, Palette.Muted).rectTransform, 4f, 30f, 736f, 20f);
			y += 54f;
		}
		return y + 6f;
	}

	private static float BuildFooter(float y)
	{
		RectTransform rectTransform = Ui.Node(_body, "Footer");
		Ui.Band(rectTransform, y, 76f);
		Ui.Backdrop(rectTransform, "Fill", Palette.FootBg);
		RectTransform rectTransform2 = Ui.Node(rectTransform, "Buttons");
		Ui.Place(rectTransform2, new Vector2(1f, 1f), new Vector2(-22f, -16f));
		Ui.HStack(rectTransform2, 12f, TextAnchor.MiddleRight);
		ContentSizeFitter contentSizeFitter = rectTransform2.gameObject.AddComponent<ContentSizeFitter>();
		contentSizeFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
		contentSizeFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
		float num = 0f;
		switch (_page)
		{
		case Page.Players:
			if (Roster.Connected)
			{
				num += ModButton.Create(rectTransform2, "Pause", Lang.Get(TimeScaleSync.SharedPause ? "MP/Hub/ResumeAll" : "MP/Hub/PauseAll"), ButtonStyle.Secondary, () =>
				{
					if (!Roster.Preview)
					{
						TimeScaleSync.SetSharedPause(!TimeScaleSync.SharedPause);
					}
					Build();
				}).Width + 12f;
			}
			if (!Roster.Active)
			{
				break;
			}
			num += ModButton.Create(rectTransform2, "Stop", Lang.Get(Roster.IsHost ? "MP/Hub/CloseLobby" : "MP/Hub/LeaveLobby"), ButtonStyle.Danger, () =>
			{
				if (!Roster.Preview)
				{
					if (MpSession.IsHost)
					{
						MpSession.Stop("stopped from the pause menu");
						Build();
					}
					else
					{
						LeaveMenu();
						MpSession.Stop("stopped from the pause menu");
					}
				}
			}).Width + 12f;
			break;
		case Page.Connection:
			_copy = TextLink.Create(rectTransform, "Copy", Lang.Get("MP/Join/CopyReport"), CopyReport);
			_copy.Label.alignment = TextAlignmentOptions.MidlineLeft;
			Ui.Place(_copy.Rect, new Vector2(0f, 1f), new Vector2(22f, -26f));
			FooterNote(rectTransform, Lang.Get("MP/Hub/Link/CopyNote"), 22f + _copy.Width + 16f, 0f);
			break;
		case Page.Settings:
			FooterNote(rectTransform, Lang.Get("MP/Hub/Settings/Note"), 22f, 0f);
			break;
		case Page.Switches:
			if (!GuestView)
			{
				num += ModButton.Create(rectTransform2, "AllOn", Lang.Get("MP/Hub/Switches/AllOn"), ButtonStyle.Secondary, () =>
				{
					foreach (var item in Features.All())
					{
						ConfigEntry<bool> configEntry = Features.Entry(item.feature);
						if (configEntry != null)
						{
							configEntry.Value = true;
						}
					}
					Build();
				}).Width + 12f;
			}
			FooterNote(rectTransform, Lang.Get("MP/Hub/Switches/Note"), 22f, num);
			break;
		}
		return y + 76f;
	}

	private static void FooterNote(RectTransform footer, string text, float left, float right)
	{
		Ui.TopLeft(Ui.Text(footer, "Note", text, 13.5f, Palette.Muted, TextAlignmentOptions.MidlineLeft, wrap: true).rectTransform, left, 0f, 900f - left - 22f - right, 76f);
	}

	private static string Ago(float seconds)
	{
		int num = Mathf.FloorToInt(seconds / 60f);
		if (num >= 1)
		{
			return Lang.Count("MP/Hub/MinutesAgo", num);
		}
		return Lang.Get("MP/Hub/JustNow");
	}

	private static void SetText(TMP_Text label, string text)
	{
		if (label != null && label.text != text)
		{
			label.text = text;
		}
	}

	private static void CopyReport()
	{
		string systemCopyBuffer;
		try
		{
			using (Lang.English())
			{
				systemCopyBuffer = BuildReport();
			}
		}
		catch (Exception ex)
		{
			MpLog.Error("could not build the session report: " + ex);
			return;
		}
		GUIUtility.systemCopyBuffer = systemCopyBuffer;
		MpLog.Info("session report copied to the clipboard");
		if (_copy != null)
		{
			_copy.SetLabel(Lang.Get("MP/Join/Copied"));
			_copiedUntil = Time.realtimeSinceStartup + 1.5f;
		}
	}

	private static string BuildReport()
	{
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.AppendLine("COTL MP Steam session report");
		stringBuilder.AppendLine($"State: {Roster.State}, role {MpSession.Role}, peer {Roster.PeerName}");
		stringBuilder.AppendLine($"Round trip {Roster.RoundTripMs} ms, Steam ping {Roster.SteamPingMs} ms");
		if (Roster.LinkStatus(out var status))
		{
			stringBuilder.AppendLine($"Quality local {status.m_flConnectionQualityLocal:0.00}, remote {status.m_flConnectionQualityRemote:0.00}");
			stringBuilder.AppendLine($"In {Kb(status.m_flInBytesPerSec)} KB/s, out {Kb(status.m_flOutBytesPerSec)} KB/s, send rate {Plugin.NetworkSendRateKB.Value} KB/s, pending reliable {status.m_cbPendingReliable} B");
		}
		stringBuilder.AppendLine(string.Format("COTL MP Steam {0} (protocol {1}), game {2}, {3} mods", Plugin.PluginVer, Protocol.Version, Application.version, ModParity.Local().Count));
		stringBuilder.AppendLine($"Sync switches off this session: {Features.OffThisSession()}, shared rewards {Features.SharedRewards}");
		stringBuilder.AppendLine(TransfersText());
		stringBuilder.AppendLine();
		stringBuilder.AppendLine($"Last {200} log lines:");
		foreach (string item in LogTail(200))
		{
			stringBuilder.AppendLine(item);
		}
		return stringBuilder.ToString();
	}

	private static IEnumerable<string> LogTail(int count)
	{
		string path = Path.Combine(Paths.BepInExRootPath, "LogOutput.log");
		if (!File.Exists(path))
		{
			return new string[1] { "(no LogOutput.log)" };
		}
		using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		using StreamReader streamReader = new StreamReader(stream);
		Queue<string> queue = new Queue<string>(count);
		string item;
		while ((item = streamReader.ReadLine()) != null)
		{
			if (queue.Count == count)
			{
				queue.Dequeue();
			}
			queue.Enqueue(item);
		}
		return queue.ToList();
	}
}
