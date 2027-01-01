using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using COTL_MP_Steam.Session;
using Steamworks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal static class JoinFriendPanel
{
	private sealed class AvatarSlot
	{
		public RawImage Raw;

		public Image Placeholder;

		public CSteamID Id;
	}

	private const int LayerOffset = 40;

	private const float PanelWidth = 700f;

	private const float Pad = 22f;

	private const float Inner = 656f;

	private const float EdgeGap = 16f;

	private const float RowHeight = 68f;

	private const float RowGap = 8f;

	private const int RowsMax = 5;

	private const float EmptyHeight = 110f;

	private const float FooterHeight = 76f;

	private const float AvatarSize = 44f;

	private const float RowPad = 12f;

	private const float TextLeft = 68f;

	private const float RefreshSeconds = 3f;

	private const string Dot = "  ·  ";

	private static readonly object Owner = new object();

	private static readonly List<AvatarSlot> Avatars = new List<AvatarSlot>();

	private static RectTransform _layer;

	private static RectTransform _panel;

	private static RectTransform _content;

	private static FriendLobbies _scan;

	private static string _signature;

	private static float _nextScan;

	private static float _scrollY;

	public static bool Showing => _panel != null;

	public static void Show()
	{
		if (Showing)
		{
			return;
		}
		try
		{
			SteamAvatars.Init();
			_scan = new FriendLobbies();
			_signature = null;
			_scrollY = 0f;
			_nextScan = 0f;
			InputLock.Hold(Owner);
			Refresh();
		}
		catch (Exception ex)
		{
			MpLog.Error("could not show the join-a-friend panel: " + ex);
			Hide();
		}
	}

	public static void Hide()
	{
		if (_panel != null)
		{
			UnityEngine.Object.Destroy(_panel.gameObject);
		}
		_panel = null;
		_content = null;
		Avatars.Clear();
		if (_layer != null)
		{
			_layer.gameObject.SetActive(value: false);
		}
		_scan?.Dispose();
		_scan = null;
		_signature = null;
		InputLock.Release(Owner);
	}

	internal static void Tick()
	{
		if (_panel == null)
		{
			return;
		}
		InputLock.Reassert();
		if (Input.GetKeyDown(KeyCode.Escape) || MpSession.Active)
		{
			Hide();
			return;
		}
		if (_scan != null && (_scan.Dirty || Time.unscaledTime >= _nextScan))
		{
			Refresh();
		}
		FillAvatars();
	}

	private static void Refresh()
	{
		_nextScan = Time.unscaledTime + 3f;
		List<FriendEntry> entries = _scan.Scan();
		string text = Signature(entries);
		if (!(_panel != null) || !(text == _signature))
		{
			_signature = text;
			Build(entries);
		}
	}

	private static string Signature(List<FriendEntry> entries)
	{
		StringBuilder stringBuilder = new StringBuilder();
		foreach (FriendEntry entry in entries)
		{
			stringBuilder.Append(entry.Friend.m_SteamID).Append(':').Append((int)entry.Status)
				.Append(':')
				.Append(entry.Players)
				.Append('/')
				.Append(entry.Max)
				.Append(':')
				.Append(entry.Day)
				.Append(':')
				.Append(entry.Version)
				.Append(':')
				.Append(entry.VersionMismatch ? 1 : 0)
				.Append(';');
		}
		return stringBuilder.ToString();
	}

	private static void EnsureLayer()
	{
		if (_layer == null)
		{
			_layer = ModCanvas.CreateLayer("JoinFriendPanel", 40, interactive: true);
			_layer.gameObject.AddComponent<JoinFriendPanelDriver>();
			Ui.Stretch(Ui.Solid(_layer, "Dim", Palette.Dim, null, raycast: true).rectTransform);
		}
		if (!_layer.gameObject.activeSelf)
		{
			_layer.gameObject.SetActive(value: true);
		}
	}

	private static void Build(List<FriendEntry> entries)
	{
		EnsureLayer();
		if (_panel != null)
		{
			if (_content != null)
			{
				_scrollY = _content.anchoredPosition.y;
			}
			UnityEngine.Object.Destroy(_panel.gameObject);
		}
		Avatars.Clear();
		Plate plate = Plate.Create(_layer, "Panel", Palette.Plate, 14, raycast: true, Elevation.High, clip: false, edge: true);
		_panel = plate.Rect;
		RectTransform content = plate.Content;
		Ui.Place(_panel, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(700f, 200f));
		RectTransform rectTransform = Ui.Node(content, "Header");
		Ui.Band(rectTransform, 0f, 66f);
		Ui.Backdrop(rectTransform, "Fill", Palette.HeadBg);
		Ui.TopLeft(Ui.Heading(rectTransform, "Title", Lang.Get("MP/JoinFriend/Title"), 28f, Palette.Heading).rectTransform, 22f, 0f, 656f, 66f);
		float num = 82f;
		num += ((entries.Count == 0) ? BuildEmpty(content, num) : BuildList(content, num, entries));
		num += 16f;
		num = BuildFooter(content, num);
		_panel.sizeDelta = new Vector2(700f, num);
	}

	private static float BuildEmpty(Transform body, float y)
	{
		_content = null;
		Ui.TopLeft(Ui.Text(body, "Empty", Lang.Get("MP/JoinFriend/Empty"), 19f, Palette.Faint, TextAlignmentOptions.Center).rectTransform, 22f, y, 656f, 110f);
		return 110f;
	}

	private static float BuildList(Transform body, float y, List<FriendEntry> entries)
	{
		float num = (float)entries.Count * 68f + (float)(entries.Count - 1) * 8f;
		int num2 = Mathf.Min(entries.Count, 5);
		float num3 = (float)num2 * 68f + (float)(num2 - 1) * 8f;
		bool flag = num > num3 + 0.5f;
		Image image = Ui.Solid(body, "List", Color.clear, null, raycast: true);
		image.canvasRenderer.cullTransparentMesh = true;
		image.gameObject.AddComponent<RectMask2D>();
		Ui.TopLeft(image.rectTransform, 22f, y, 656f, num3);
		_content = Ui.Node(image.rectTransform, "Content");
		Ui.Band(_content, 0f, num);
		ScrollRect scrollRect = image.gameObject.AddComponent<ScrollRect>();
		scrollRect.horizontal = false;
		scrollRect.vertical = true;
		scrollRect.movementType = ScrollRect.MovementType.Clamped;
		scrollRect.inertia = false;
		scrollRect.scrollSensitivity = 68f;
		scrollRect.viewport = image.rectTransform;
		scrollRect.content = _content;
		scrollRect.enabled = flag;
		for (int i = 0; i < entries.Count; i++)
		{
			BuildRow(_content, (float)i * 76f, entries[i]);
		}
		_content.anchoredPosition = new Vector2(0f, flag ? Mathf.Clamp(_scrollY, 0f, num - num3) : 0f);
		return num3;
	}

	private static void BuildRow(RectTransform parent, float top, FriendEntry entry)
	{
		Plate plate = Plate.Create(parent, "Row", Palette.Surface2, 10);
		Ui.TopLeft(plate.Rect, 0f, top, 656f, 68f);
		RectTransform rect = plate.Rect;
		Image image = Ui.Solid(rect, "AvatarPlaceholder", Palette.Tint2, Ui.RoundedSprite(6));
		Ui.Place(image.rectTransform, new Vector2(0f, 0.5f), new Vector2(12f, 0f), new Vector2(44f, 44f));
		RawImage rawImage = Ui.Node(rect, "Avatar").gameObject.AddComponent<RawImage>();
		rawImage.raycastTarget = false;
		rawImage.enabled = false;
		Ui.Place(rawImage.rectTransform, new Vector2(0f, 0.5f), new Vector2(12f, 0f), new Vector2(44f, 44f));
		Avatars.Add(new AvatarSlot
		{
			Raw = rawImage,
			Placeholder = image,
			Id = entry.Friend
		});
		float num = 12f;
		if (entry.Status == FriendStatus.Hosting)
		{
			ModButton modButton = ModButton.Create(rect, "Join", Lang.Get("MP/JoinFriend/Join"), (!entry.VersionMismatch) ? ButtonStyle.Primary : ButtonStyle.Secondary, () =>
			{
				Join(entry);
			});
			modButton.Interactable = !entry.Full;
			Ui.Place(modButton.Rect, new Vector2(1f, 0.5f), new Vector2(0f - num, 0f));
			num += modButton.Width + 12f;
			if (entry.VersionMismatch)
			{
				string text = ((entry.Version.Length > 0) ? Ui.Escape(entry.Version) : Lang.Get("MP/JoinFriend/UnknownVersion"));
				Chip chip = Chip.Create(rect, "Version", Ui.Colour(Lang.Get("MP/JoinFriend/VersionDiffers", text), Palette.Warn), Tone.Warn);
				chip.Paint(Palette.FillWarn);
				Ui.Place(chip.Rect, new Vector2(1f, 0.5f), new Vector2(0f - num, 0f));
				num += chip.Width + 12f;
			}
		}
		float width = 588f - num;
		Ui.TopLeft(Ui.Text(rect, "Name", entry.Name, 19f, Palette.TextEmph).rectTransform, 68f, 9f, width, 28f);
		Ui.TopLeft(Ui.Text(rect, "Status", SubLine(entry), 16f, Palette.Muted, TextAlignmentOptions.MidlineLeft, wrap: false, rich: true).rectTransform, 68f, 37f, width, 22f);
	}

	private static string SubLine(FriendEntry entry)
	{
		switch (entry.Status)
		{
		case FriendStatus.Hosting:
		{
			string text = Ui.Colour(Lang.Get("MP/JoinFriend/Hosting"), Palette.Ok) + "  ·  " + ((entry.Max > 0) ? Lang.Get("MP/JoinFriend/Players", entry.Players.ToString(CultureInfo.InvariantCulture), entry.Max.ToString(CultureInfo.InvariantCulture)) : Lang.Count("MP/JoinFriend/PlayersOnly", entry.Players));
			if (entry.Day > 0)
			{
				text = text + "  ·  " + Lang.Get("MP/JoinFriend/Day", entry.Day.ToString(CultureInfo.InvariantCulture));
			}
			return text;
		}
		case FriendStatus.InSession:
			return Lang.Get("MP/JoinFriend/InSession");
		default:
			return Lang.Get("MP/JoinFriend/Solo");
		}
	}

	private static float BuildFooter(Transform body, float y)
	{
		RectTransform rectTransform = Ui.Node(body, "Footer");
		Ui.Band(rectTransform, y, 76f);
		Ui.Backdrop(rectTransform, "Fill", Palette.FootBg);
		TextLink textLink = TextLink.Create(rectTransform, "Steam", Lang.Get("MP/JoinFriend/OpenSteam"), OpenSteamFriends);
		textLink.Label.alignment = TextAlignmentOptions.MidlineLeft;
		Ui.Place(textLink.Rect, new Vector2(0f, 1f), new Vector2(22f, -24f));
		Ui.Place(ModButton.Create(rectTransform, "Close", Lang.Get("MP/Common/Close"), ButtonStyle.Secondary, Hide).Rect, new Vector2(1f, 1f), new Vector2(-22f, -14f));
		return y + 76f;
	}

	private static void FillAvatars()
	{
		foreach (AvatarSlot avatar in Avatars)
		{
			if (!(avatar.Raw == null) && !avatar.Raw.enabled)
			{
				Texture2D texture2D = SteamAvatars.Get(avatar.Id);
				if (!(texture2D == null))
				{
					avatar.Raw.texture = texture2D;
					avatar.Raw.enabled = true;
					avatar.Placeholder.enabled = false;
				}
			}
		}
	}

	private static void OpenSteamFriends()
	{
		Hide();
		MpSession.Say(Lang.Get("MP/Notice/PickFriend"));
		SteamFriends.ActivateGameOverlay("friends");
	}

	private static void Join(FriendEntry entry)
	{
		Hide();
		if (MpSession.Active)
		{
			MpSession.Say(Lang.Get("MP/Notice/AlreadyJoining"));
			return;
		}
		MpLog.Info($"joining {entry.Name}'s lobby {entry.Lobby.m_SteamID} from the friend list");
		MpSession.JoinLobby(entry.Lobby);
	}
}
