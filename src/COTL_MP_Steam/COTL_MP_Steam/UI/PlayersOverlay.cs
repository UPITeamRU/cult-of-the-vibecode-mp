using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal static class PlayersOverlay
{
	private const int LayerOffset = 20;

	private const float Width = 440f;

	private const float Top = 110f;

	private const float Pad = 16f;

	private const float HeaderHeight = 42f;

	private const float Row = 44f;

	private const float DownloadRow = 62f;

	private const float FooterHeight = 30f;

	private const float AvatarSize = 28f;

	private const int MaxRows = 6;

	private const float LingerSeconds = 3f;

	private const float RefreshSeconds = 0.25f;

	private static readonly List<RosterRow> Rows = new List<RosterRow>();

	private static RectTransform _layer;

	private static RectTransform _card;

	private static string _signature;

	private static float _nextRefresh;

	private static bool _downloading;

	private static float _lingerUntil;

	public static void Update()
	{
		float realtimeSinceStartup = Time.realtimeSinceStartup;
		bool anyDownload = Roster.AnyDownload;
		if (anyDownload)
		{
			_downloading = true;
		}
		else if (_downloading)
		{
			_downloading = false;
			_lingerUntil = realtimeSinceStartup + 3f;
			if (MpSession.IsHost)
			{
				Toasts.Show(Tone.Ok, "✓", Lang.Get("MP/Toast/DownloadDone", Ui.Escape(Roster.PeerName)));
			}
		}
		bool flag = Roster.Preview && UiPreview.OverlayStep;
		bool flag2 = (anyDownload || realtimeSinceStartup < _lingerUntil) | flag;
		bool flag3 = Held();
		bool num = MpSession.Active && Slots.InPlayableScene && (flag3 | flag2);
		bool flag4 = Roster.Preview && (flag3 | flag);
		if (!(num | flag4) || MultiplayerHub.Showing || HandshakePanel.Showing)
		{
			Hide();
		}
		else if (!(_card != null) || !(realtimeSinceStartup < _nextRefresh))
		{
			_nextRefresh = realtimeSinceStartup + 0.25f;
			Roster.Fill(Rows);
			string text = ((flag2 && !flag3) ? Lang.Get("MP/Overlay/Pinned", Badge.KeyName()) : Lang.Get("MP/Overlay/Hint"));
			string text2 = Signature(text);
			if (!(_card != null) || !(text2 == _signature))
			{
				_signature = text2;
				Build(text);
			}
		}
	}

	private static bool Held()
	{
		if (Plugin.OverlayKey == null || ChatBox.Typing)
		{
			return false;
		}
		KeyboardShortcut value = Plugin.OverlayKey.Value;
		if (value.MainKey != KeyCode.None)
		{
			return value.IsPressed();
		}
		return false;
	}

	private static string Signature(string footer)
	{
		StringBuilder stringBuilder = new StringBuilder(footer).Append('|').Append(Roster.StateText());
		foreach (RosterRow row in Rows)
		{
			stringBuilder.Append('|').Append(row.Id.m_SteamID).Append(row.Role)
				.Append(row.PingMs)
				.Append(row.Downloading ? row.ProgressText : "");
		}
		return stringBuilder.ToString();
	}

	private static void Hide()
	{
		if (!(_card == null))
		{
			Object.Destroy(_card.gameObject);
			_card = null;
			_signature = null;
			_layer.gameObject.SetActive(value: false);
		}
	}

	private static void Build(string footerText)
	{
		if (_layer == null)
		{
			_layer = ModCanvas.CreateLayer("PlayersOverlay", 20);
		}
		if (!_layer.gameObject.activeSelf)
		{
			_layer.gameObject.SetActive(value: true);
		}
		if (_card != null)
		{
			Object.Destroy(_card.gameObject);
		}
		Plate plate = Plate.Create(_layer, "Card", Palette.Plate, 12, raycast: false, Elevation.High, clip: true);
		_card = plate.Rect;
		RectTransform content = plate.Content;
		RectTransform rectTransform = Ui.Node(content, "Header");
		Ui.Band(rectTransform, 0f, 42f);
		Ui.Backdrop(rectTransform, "Fill", Palette.HeadBg);
		Ui.TopLeft(Ui.Heading(rectTransform, "Title", Lang.Get("MP/Hub/Title"), 17f, Palette.Heading).rectTransform, 16f, 0f, 200f, 42f);
		int num = Roster.Downloads(Rows);
		string text = ((num > 0) ? Lang.Get("MP/Overlay/Downloading", num) : Roster.StateText());
		Ui.TopLeft(Ui.Text(rectTransform, "State", text, 16f, (num > 0) ? Palette.Info : Palette.Muted, TextAlignmentOptions.MidlineRight).rectTransform, 204f, 0f, 220f, 42f);
		float num2 = 46f;
		int num3 = Mathf.Min(Rows.Count, 6);
		for (int i = 0; i < num3; i++)
		{
			num2 = BuildRow(content, num2, Rows[i]);
		}
		if (Rows.Count > num3)
		{
			Ui.TopLeft(Ui.Text(content, "More", Lang.Get("MP/Hub/MorePlayers", Rows.Count - num3), 13.5f, Palette.Muted).rectTransform, 16f, num2, 408f, 24f);
			num2 += 24f;
		}
		RectTransform rectTransform2 = Ui.Node(content, "Footer");
		Ui.Band(rectTransform2, num2 + 4f, 30f);
		Ui.Backdrop(rectTransform2, "Fill", Palette.FootBg);
		Ui.Stretch(Ui.Text(rectTransform2, "Hint", footerText, 13.5f, Palette.Faint, TextAlignmentOptions.Center).rectTransform, 16f, 0f, 16f);
		num2 += 34f;
		Ui.Place(_card, new Vector2(0.5f, 1f), new Vector2(0f, -110f), new Vector2(440f, num2));
	}

	private static float BuildRow(RectTransform body, float y, RosterRow row)
	{
		float num = (row.Downloading ? 62f : 44f);
		RectTransform rectTransform = Ui.Node(body, "Row");
		Ui.TopLeft(rectTransform, 16f, y, 408f, num);
		float num2 = 408f;
		Plate plate = Plate.Create(rectTransform, "Avatar", Palette.Tint2, Mathf.RoundToInt(14f), raycast: false, Elevation.Flat, clip: true);
		Ui.TopLeft(plate.Rect, 0f, 8f, 28f, 28f);
		Texture2D texture2D = SteamAvatars.Get(row.Id);
		if (texture2D != null)
		{
			RawImage rawImage = Ui.Node(plate.Content, "Image").gameObject.AddComponent<RawImage>();
			rawImage.raycastTarget = false;
			rawImage.texture = texture2D;
			Ui.Stretch(rawImage.rectTransform);
		}
		string text = Ui.Colour(Ui.Escape(row.Name), Palette.TextEmph) + (row.Self ? (" " + Ui.Colour(Lang.Get("MP/Hub/You"), Palette.Muted)) : "") + "  " + Ui.Size(Ui.Colour(Ui.Escape(row.Role), Palette.Muted), 13.5f);
		Ui.TopLeft(Ui.Text(rectTransform, "Name", text, 16f, Palette.TextEmph, TextAlignmentOptions.MidlineLeft, wrap: false, rich: true).rectTransform, 38f, 0f, num2 - 38f - 80f, 44f);
		if (!row.Self)
		{
			Ui.TopLeft(Ui.Text(rectTransform, "Ping", Roster.PingText(row.PingMs), 16f, Palette.StatusOf(Roster.PingTone(row.PingMs)), TextAlignmentOptions.MidlineRight).rectTransform, num2 - 80f, 0f, 80f, 44f);
		}
		if (row.Downloading)
		{
			Ui.TopLeft(Ui.Text(rectTransform, "Progress", row.ProgressText, 13.5f, Palette.TextSoft).rectTransform, 38f, 36f, num2 - 38f, 18f);
			ProgressBar progressBar = ProgressBar.Create(rectTransform, "Bar", Palette.Accent);
			Ui.TopLeft(progressBar.Rect, 38f, 56f, num2 - 38f, 6f);
			progressBar.Value = row.Progress;
		}
		return y + num;
	}
}
