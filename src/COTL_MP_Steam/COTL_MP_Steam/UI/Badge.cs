using System.Collections.Generic;
using System.Linq;
using System.Text;
using BepInEx.Configuration;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using Lamb.UI;
using Steamworks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal static class Badge
{
	private sealed class Extra
	{
		public Image Rule;

		public TextMeshProUGUI Label;
	}

	public const float Side = 16f;

	public const float Lift = 36f;

	public const float Height = 40f;

	public const float ChatGap = 8f;

	private const int LayerOffset = 15;

	private const float TagBottom = 6f;

	private const float TagHeight = 20f;

	private const float RefreshSeconds = 0.25f;

	private const float AvatarSize = 28f;

	private const float DotSize = 9f;

	private const float PadLeft = 6f;

	private const float PadRight = 14f;

	private const float PadSolo = 14f;

	private const float Gap = 10f;

	private const float KeyHeight = 24f;

	private const float KeyText = 15f;

	private const float KeyMinWidth = 26f;

	private const float ExtraGap = 10f;

	private const float LostBelow = 0.9f;

	private const int MaxExtras = 3;

	private const float PulseSpeed = 3f;

	private static readonly List<string> Extras = new List<string>();

	private static readonly StringBuilder Signature = new StringBuilder();

	private static readonly Extra[] ExtraViews = new Extra[3];

	private static bool _built;

	private static RectTransform _layer;

	private static Plate _pill;

	private static Plate _tag;

	private static TextMeshProUGUI _tagText;

	private static Image _tagOutline;

	private static Plate _avatar;

	private static RawImage _avatarImage;

	private static Image _lead;

	private static TextMeshProUGUI _label;

	private static Image _dot;

	private static TextMeshProUGUI _ping;

	private static Plate _key;

	private static TextMeshProUGUI _keyText;

	private static string _shown = "";

	private static string _tagShown = "";

	private static float _nextRefresh;

	private static bool _pulsing;

	private static float _shownInset = -1f;

	private static bool _wasShowing;

	private static bool _shownTop;

	public static float Inset { get; private set; }

	public static float ChatBottom => 84f + Inset;

	public static string KeyName()
	{
		KeyboardShortcut keyboardShortcut = Plugin.OverlayKey?.Value ?? KeyboardShortcut.Empty;
		if (keyboardShortcut.MainKey == KeyCode.None)
		{
			return "";
		}
		if (keyboardShortcut.MainKey != KeyCode.BackQuote || keyboardShortcut.Modifiers.Any())
		{
			return keyboardShortcut.ToString();
		}
		return "~";
	}

	public static void Update()
	{
		if (!_built)
		{
			Build();
		}
		float unscaledTime = Time.unscaledTime;
		if (_pulsing && _lead != null)
		{
			_lead.color = Palette.WithAlpha(Palette.Info, 0.55f + 0.45f * Mathf.Sin(unscaledTime * 3f));
		}
		if (!(unscaledTime < _nextRefresh))
		{
			_nextRefresh = unscaledTime + 0.25f;
			Refresh();
		}
	}

	private static void Build()
	{
		_built = true;
		_layer = ModCanvas.CreateLayer("Badge", 15);
		_tag = Plate.Create(_layer, "IdentityTag", Palette.Hud, 6);
		_tagOutline = Ui.Solid(_tag.Rect, "Outline", Palette.WithAlpha(Palette.Bad, 0.45f), Ui.OutlineSprite(6));
		Ui.Stretch(_tagOutline.rectTransform);
		_tagText = Ui.Text(_tag.Rect, "Text", "", 12f, Palette.Muted, TextAlignmentOptions.Center);
		_tagText.overflowMode = TextOverflowModes.Overflow;
		Ui.Stretch(_tagText.rectTransform);
		_tag.Rect.gameObject.SetActive(value: false);
		_pill = Plate.Create(_layer, "Pill", Palette.Hud, 20);
		_avatar = Plate.Create(_pill.Rect, "Avatar", Palette.Tint2, 14, raycast: false, Elevation.Flat, clip: true);
		_avatarImage = Ui.Node(_avatar.Content, "Image").gameObject.AddComponent<RawImage>();
		_avatarImage.raycastTarget = false;
		Ui.Stretch(_avatarImage.rectTransform);
		_avatarImage.gameObject.SetActive(value: false);
		_lead = Ui.Solid(_pill.Rect, "Lead", Palette.Accent, Ui.RoundedSprite(5));
		_label = Ui.Text(_pill.Rect, "Label", "", 16f, Palette.TextEmph);
		_label.overflowMode = TextOverflowModes.Overflow;
		_dot = Ui.Solid(_pill.Rect, "Dot", Palette.Ok, Ui.RoundedSprite(5));
		_ping = Ui.Text(_pill.Rect, "Ping", "", 16f, Palette.Ok);
		_ping.overflowMode = TextOverflowModes.Overflow;
		_key = Plate.Create(_pill.Rect, "Key", Palette.Tint2, 5);
		_keyText = Ui.Text(_key.Rect, "Text", "", 15f, Palette.Text, TextAlignmentOptions.Center);
		_keyText.overflowMode = TextOverflowModes.Overflow;
		Ui.Stretch(_keyText.rectTransform);
		for (int i = 0; i < 3; i++)
		{
			Image rule = Ui.Solid(_pill.Rect, "ExtraRule" + i, Palette.HeaderRule);
			TextMeshProUGUI textMeshProUGUI = Ui.Text(_pill.Rect, "Extra" + i, "", 14f, Palette.Info);
			textMeshProUGUI.overflowMode = TextOverflowModes.Overflow;
			ExtraViews[i] = new Extra
			{
				Rule = rule,
				Label = textMeshProUGUI
			};
		}
		_pill.Rect.gameObject.SetActive(value: false);
	}

	private static void Refresh()
	{
		float inset = (Inset = Mathf.Max(PreReleaseBanner.BottomLeftInsetPixels, EditorSync.ChromeInsetBottomPixels) / Mathf.Max(0.0001f, ModCanvas.ScaleFactor));
		bool top = UIMenuBase.ActiveMenus.Count > 0;
		bool pillShown = RefreshPill(inset, top);
		RefreshTag(inset, top, pillShown);
	}

	private static void RefreshTag(float inset, bool top, bool pillShown)
	{
		string tag = PreReleaseBanner.Tag;
		if (tag == null)
		{
			if (_tag.Rect.gameObject.activeSelf)
			{
				_tag.Rect.gameObject.SetActive(value: false);
			}
			return;
		}
		bool wrongApp = PreReleaseBanner.WrongApp;
		string text = (wrongApp ? "!" : "=") + tag;
		if (!_tag.Rect.gameObject.activeSelf)
		{
			_tag.Rect.gameObject.SetActive(value: true);
		}
		if (text != _tagShown)
		{
			_tagShown = text;
			_tagText.text = tag;
			_tagText.color = (wrongApp ? Palette.BadSoft : Palette.Muted);
			_tagOutline.enabled = wrongApp;
			float x = Mathf.Ceil(Ui.Measure(_tagText, tag).x) + 16f;
			_tag.Rect.sizeDelta = new Vector2(x, 20f);
		}
		if (top)
		{
			Ui.Place(_tag.Rect, new Vector2(0f, 1f), new Vector2(16f, 0f - (16f + (pillShown ? 46f : 0f))));
		}
		else
		{
			Ui.Place(_tag.Rect, Vector2.zero, new Vector2(16f, 6f + inset));
		}
	}

	private static bool RefreshPill(float inset, bool top)
	{
		bool preview = Roster.Preview;
		SessionState sessionState = (preview ? UiPreview.BadgeState : MpSession.State);
		if (sessionState == SessionState.Idle)
		{
			if (_wasShowing)
			{
				_wasShowing = false;
				_pill.Rect.gameObject.SetActive(value: false);
				_pulsing = false;
				_shown = "";
			}
			return false;
		}
		string text = Roster.PeerName ?? "";
		CSteamID id = (preview ? CSteamID.Nil : MpSession.Peer);
		bool flag = sessionState == SessionState.Connected;
		int num = (preview ? UiPreview.BadgePing : MpSession.NetPingMs);
		Tone tone = (flag ? PingTone(num, preview) : Tone.Neutral);
		Texture2D texture2D = (flag ? SteamAvatars.Get(id) : null);
		Collect(preview);
		Signature.Clear();
		Signature.Append((int)sessionState).Append('|').Append(text)
			.Append('|')
			.Append(num)
			.Append('|')
			.Append((int)tone)
			.Append('|')
			.Append(texture2D != null)
			.Append('|')
			.Append(KeyName());
		foreach (string extra in Extras)
		{
			Signature.Append('|').Append(extra);
		}
		string text2 = Signature.ToString();
		bool flag2 = !Mathf.Approximately(inset, _shownInset) || top != _shownTop;
		if (text2 == _shown && !flag2 && _wasShowing)
		{
			return true;
		}
		_shown = text2;
		_shownInset = inset;
		_shownTop = top;
		_wasShowing = true;
		Layout(sessionState, text, num, tone, texture2D);
		if (top)
		{
			Ui.Place(_pill.Rect, new Vector2(0f, 1f), new Vector2(16f, -16f));
		}
		else
		{
			Ui.Place(_pill.Rect, Vector2.zero, new Vector2(16f, 36f + inset));
		}
		return true;
	}

	private static void Collect(bool preview)
	{
		Extras.Clear();
		if (preview)
		{
			if (UiPreview.BadgeBusy)
			{
				Extras.Add(Lang.Get("MP/Badge/SendingContent", 62));
			}
		}
		else if (MpSession.Connected)
		{
			if (SaveHandoff.Sending)
			{
				Extras.Add(Lang.Get("MP/Badge/SendingSave", Percent(SaveHandoff.Progress)));
			}
			else if (SaveHandoff.Receiving)
			{
				Extras.Add(Lang.Get("MP/Badge/ReceivingSave", Percent(SaveHandoff.Progress)));
			}
			if (FileTransfer.TotalToReceive > 0 && FileTransfer.TotalReceived < FileTransfer.TotalToReceive)
			{
				Extras.Add(Lang.Get("MP/Badge/DownloadingContent", Percent((float)FileTransfer.TotalReceived / (float)FileTransfer.TotalToReceive)));
			}
			else if (FileTransfer.TotalToSend > 0 && FileTransfer.TotalSent < FileTransfer.TotalToSend)
			{
				Extras.Add(Lang.Get("MP/Badge/SendingContent", Percent((float)FileTransfer.TotalSent / (float)FileTransfer.TotalToSend)));
			}
			if (EditorSync.RemoteEditing)
			{
				Extras.Add(Lang.Get("MP/Badge/CoEditing"));
			}
		}
	}

	private static int Percent(float fraction)
	{
		return Mathf.Clamp(Mathf.FloorToInt(fraction * 100f), 0, 100);
	}

	private static Tone PingTone(int ms, bool preview)
	{
		if (!preview && Roster.LinkStatus(out var status) && Lost(status))
		{
			return Tone.Bad;
		}
		return Roster.PingTone(ms);
	}

	private static bool Lost(SteamNetConnectionRealTimeStatus_t status)
	{
		float flConnectionQualityLocal = status.m_flConnectionQualityLocal;
		float flConnectionQualityRemote = status.m_flConnectionQualityRemote;
		if (!(flConnectionQualityLocal >= 0f) || !(flConnectionQualityLocal < 0.9f))
		{
			if (flConnectionQualityRemote >= 0f)
			{
				return flConnectionQualityRemote < 0.9f;
			}
			return false;
		}
		return true;
	}

	private static void Layout(SessionState state, string peer, int ping, Tone tone, Texture avatar)
	{
		bool flag = state == SessionState.Connected;
		float num = (flag ? 6f : 14f);
		Vector2 vector = new Vector2(0f, 0.5f);
		_pill.Rect.gameObject.SetActive(value: true);
		_avatar.Rect.gameObject.SetActive(flag);
		_lead.gameObject.SetActive(!flag);
		_dot.gameObject.SetActive(flag);
		_ping.gameObject.SetActive(flag);
		_pulsing = state == SessionState.Joining;
		if (flag)
		{
			Ui.Place(_avatar.Rect, vector, new Vector2(num, 0f), new Vector2(28f, 28f));
			_avatarImage.gameObject.SetActive(avatar != null);
			if (avatar != null)
			{
				_avatarImage.texture = avatar;
			}
			num += 38f;
			num = PlaceLabel(_label, peer, num, vector) + 10f;
			_dot.color = ((ping < 0) ? Palette.Muted : Palette.StatusOf(tone));
			Ui.Place(_dot.rectTransform, vector, new Vector2(num, 0f), new Vector2(9f, 9f));
			num += 19f;
			_ping.color = ((ping < 0) ? Palette.Muted : Palette.StatusOf(tone));
			num = PlaceLabel(_ping, Roster.PingText(ping), num, vector);
		}
		else
		{
			_lead.color = ((state == SessionState.Hosting) ? Palette.Accent : Palette.Info);
			Ui.Place(_lead.rectTransform, vector, new Vector2(num, 0f), new Vector2(9f, 9f));
			num += 19f;
			string text;
			if (state == SessionState.Hosting)
			{
				text = Lang.Get("MP/Badge/Hosting");
			}
			else
			{
				text = ((peer.Length > 0) ? Lang.Get("MP/Badge/JoiningHost", peer) : Lang.Get("MP/Badge/Joining"));
			}
			num = PlaceLabel(_label, text, num, vector);
		}
		for (int i = 0; i < 3; i++)
		{
			Extra extra = ExtraViews[i];
			bool flag2 = flag && i < Extras.Count;
			extra.Rule.gameObject.SetActive(flag2);
			extra.Label.gameObject.SetActive(flag2);
			if (flag2)
			{
				num += 10f;
				Ui.Place(extra.Rule.rectTransform, vector, new Vector2(num, 0f), new Vector2(1f, 16f));
				num += 11f;
				num = PlaceLabel(extra.Label, Extras[i], num, vector);
			}
		}
		string text2 = KeyName();
		_key.Rect.gameObject.SetActive(text2.Length > 0);
		if (text2.Length > 0)
		{
			num += 10f;
			_keyText.text = text2;
			float num2 = Mathf.Max(26f, Mathf.Ceil(Ui.Measure(_keyText, text2).x) + 14f);
			Ui.Place(_key.Rect, vector, new Vector2(num, 0f), new Vector2(num2, 24f));
			num += num2;
		}
		_pill.Rect.sizeDelta = new Vector2(num + 14f, 40f);
	}

	private static float PlaceLabel(TextMeshProUGUI label, string text, float x, Vector2 mid)
	{
		label.text = text;
		float num = Mathf.Ceil(Ui.Measure(label, text).x) + 2f;
		Ui.Place(label.rectTransform, mid, new Vector2(x, 0f), new Vector2(num, 40f));
		return x + num;
	}
}
