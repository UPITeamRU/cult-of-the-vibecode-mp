using System.Collections.Generic;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using Lamb.UI;
using Steamworks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal static class ChatBox
{
	private struct Line
	{
		public CSteamID Author;

		public string Name;

		public string Text;

		public bool Self;
	}

	private sealed class Row
	{
		public RectTransform Rect;

		public RawImage Avatar;

		public Image Placeholder;

		public TextMeshProUGUI Text;

		public CSteamID Author;

		public bool NeedsAvatar;
	}

	private const int MaxLines = 60;

	private const int ShownLines = 8;

	private const int MaxTextLength = 200;

	private const float ShowSeconds = 10f;

	private const float FadeSeconds = 1.5f;

	private const string SelfColor = "#FF7A2E";

	private const string OtherColor = "#F3E6D4";

	private const string TextColor = "#C2BBB0";

	private const float Width = 460f;

	private const float Padding = 8f;

	private const float AvatarSize = 22f;

	private const float Gap = 6f;

	private const float LineSpacing = 4f;

	private const float FontSize = 15f;

	private const float TypedHeight = 20f;

	private const float CaretSeconds = 0.5f;

	private static readonly object LockOwner = new object();

	private static readonly List<Line> Lines = new List<Line>();

	private static readonly List<Row> Rows = new List<Row>();

	private static string _buffer = "";

	private static float _lastActivity = -100f;

	private static int _closedFrame = -1;

	private static bool _madeInactive;

	private static bool _built;

	private static RectTransform _layer;

	private static CanvasGroup _group;

	private static Plate _plate;

	private static RectTransform _typedRow;

	private static TextMeshProUGUI _typedText;

	private static string _shownTypedText;

	private static float _typedHeight = 20f;

	private static bool _caretOn = true;

	private static float _nextCaretFlip;

	private static bool _avatarsPending;

	private static float _lastInset = -1f;

	private static float _lastAlpha = -1f;

	public static readonly HashSet<ulong> Muted = new HashSet<ulong>();

	public static bool Typing { get; private set; }

	public static bool BlocksPauseMenu
	{
		get
		{
			if (!Typing)
			{
				return Time.frameCount == _closedFrame;
			}
			return true;
		}
	}

	public static bool Visible
	{
		get
		{
			if (MpSession.Active || Typing || UiPreview.Active)
			{
				return Alpha() > 0f;
			}
			return false;
		}
	}

	public static void Register()
	{
		SteamAvatars.Init();
		MpSession.Register(MsgId.Chat, OnChat);
		MpSession.OnStopped += () =>
		{
			Close();
		};
	}

	public static void Preview()
	{
		Add(new Line
		{
			Author = SteamUser.GetSteamID(),
			Name = SteamFriends.GetPersonaName(),
			Text = "hewwo, ready for the crusade?",
			Self = true
		});
		Add(new Line
		{
			Author = CSteamID.Nil,
			Name = "Preview Friend",
			Text = "omw, grabbing my hat first"
		});
	}

	public static void Update()
	{
		EnsureView();
		RefreshAvatars();
		RefreshOffset();
		RefreshVisibility();
		RefreshTyped();
		if (Typing)
		{
			HandleTyping();
		}
		else if ((Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) && MpSession.Active && Slots.InPlayableScene && UIMenuBase.ActiveMenus.Count <= 0)
		{
			Open();
		}
	}

	private static void Open()
	{
		Typing = true;
		_buffer = "";
		_lastActivity = Time.unscaledTime;
		InputLock.Hold(LockOwner);
		TakeControl();
		_caretOn = true;
		_nextCaretFlip = Time.unscaledTime + 0.5f;
		_shownTypedText = null;
		_typedHeight = 20f;
		RebuildLines();
	}

	private static void Close()
	{
		if (Typing)
		{
			Typing = false;
			_buffer = "";
			_closedFrame = Time.frameCount;
			InputLock.Release(LockOwner);
			ReturnControl();
			RebuildLines();
		}
	}

	private static void TakeControl()
	{
		_madeInactive = false;
		PlayerFarming local = Slots.Local;
		if (local == null || local.state == null)
		{
			return;
		}
		if (local.GoToAndStopping)
		{
			local.SetInactive();
			_madeInactive = true;
			return;
		}
		StateMachine.State cURRENT_STATE = local.state.CURRENT_STATE;
		if (cURRENT_STATE == StateMachine.State.Idle || cURRENT_STATE == StateMachine.State.Moving)
		{
			local.state.CURRENT_STATE = StateMachine.State.InActive;
			_madeInactive = true;
		}
	}

	private static void ReturnControl()
	{
		if (_madeInactive)
		{
			_madeInactive = false;
			PlayerFarming local = Slots.Local;
			if (!(local == null) && !(local.state == null) && (local.state.CURRENT_STATE == StateMachine.State.InActive || local.state.CURRENT_STATE == StateMachine.State.CustomAnimation))
			{
				local.state.CURRENT_STATE = StateMachine.State.Idle;
			}
		}
	}

	private static void HandleTyping()
	{
		_lastActivity = Time.unscaledTime;
		if (Input.GetKeyDown(KeyCode.Escape))
		{
			Close();
			return;
		}
		if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
		{
			string text = _buffer.Trim();
			Close();
			if (text.Length > 0)
			{
				SendLocal(text);
			}
			return;
		}
		if ((Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && Input.GetKeyDown(KeyCode.V))
		{
			Append(GUIUtility.systemCopyBuffer ?? "");
			return;
		}
		string inputString = Input.inputString;
		for (int i = 0; i < inputString.Length; i++)
		{
			char c = inputString[i];
			switch (c)
			{
			case '\b':
				if (_buffer.Length > 0)
				{
					_buffer = _buffer.Substring(0, _buffer.Length - 1);
				}
				break;
			default:
				if (!char.IsControl(c))
				{
					Append(c.ToString());
				}
				break;
			case '\n':
			case '\r':
				break;
			}
		}
	}

	private static void Append(string text)
	{
		for (int i = 0; i < text.Length; i++)
		{
			char c = text[i];
			if (_buffer.Length >= 200)
			{
				break;
			}
			if (c != '\n' && c != '\r' && !char.IsControl(c))
			{
				_buffer += c;
			}
		}
	}

	private static void SendLocal(string text)
	{
		Add(new Line
		{
			Author = SteamUser.GetSteamID(),
			Name = SteamFriends.GetPersonaName(),
			Text = text,
			Self = true
		});
		MpSession.Send(MsgId.Chat, (NetWriter w) =>
		{
			w.WriteString(text);
		}, reliable: true);
	}

	private static void OnChat(NetReader reader)
	{
		string text = reader.ReadString();
		if (!Muted.Contains(MpSession.Peer.m_SteamID))
		{
			if (text.Length > 200)
			{
				text = text.Substring(0, 200);
			}
			Add(new Line
			{
				Author = MpSession.Peer,
				Name = MpSession.PeerName,
				Text = text
			});
		}
	}

	private static void Add(Line line)
	{
		Lines.Add(line);
		if (Lines.Count > 60)
		{
			Lines.RemoveAt(0);
		}
		_lastActivity = Time.unscaledTime;
		MpLog.Info("[chat] " + line.Name + ": " + line.Text);
		EnsureView();
		RebuildLines();
	}

	private static float Alpha()
	{
		if (Typing)
		{
			return 1f;
		}
		float num = Time.unscaledTime - _lastActivity;
		if (num <= 10f)
		{
			return 1f;
		}
		if (num >= 11.5f)
		{
			return 0f;
		}
		return 1f - (num - 10f) / 1.5f;
	}

	private static void EnsureView()
	{
		if (!_built)
		{
			_built = true;
			_layer = ModCanvas.CreateLayer("Chat", 20);
			_group = _layer.gameObject.AddComponent<CanvasGroup>();
			_group.interactable = false;
			_group.blocksRaycasts = false;
			_plate = Plate.Create(_layer, "ChatPlate", Palette.Chat, 8, raycast: false, Elevation.Low);
			_plate.Rect.anchorMin = Vector2.zero;
			_plate.Rect.anchorMax = Vector2.zero;
			_plate.Rect.pivot = Vector2.zero;
			_plate.Rect.sizeDelta = new Vector2(460f, 0f);
			_plate.Rect.anchoredPosition = new Vector2(16f, Badge.ChatBottom);
			for (int i = 0; i < 8; i++)
			{
				Rows.Add(CreateRow(i));
			}
			_typedRow = Ui.Node(_plate.Rect, "Typed");
			_typedText = Ui.Text(_typedRow, "Text", "", 15f, Palette.TextEmph, TextAlignmentOptions.TopLeft, wrap: true);
			Ui.Stretch(_typedText.rectTransform);
			_typedRow.gameObject.SetActive(value: false);
			_layer.gameObject.SetActive(value: false);
		}
	}

	private static Row CreateRow(int index)
	{
		RectTransform rectTransform = Ui.Node(_plate.Rect, "Line" + index);
		RawImage rawImage = Ui.Node(rectTransform, "Avatar").gameObject.AddComponent<RawImage>();
		rawImage.raycastTarget = false;
		Image placeholder = Ui.Solid(rectTransform, "AvatarPlaceholder", Palette.Tint2);
		TextMeshProUGUI text = Ui.Text(rectTransform, "Text", "", 15f, Color.white, TextAlignmentOptions.TopLeft, wrap: true, rich: true);
		rectTransform.gameObject.SetActive(value: false);
		return new Row
		{
			Rect = rectTransform,
			Avatar = rawImage,
			Placeholder = placeholder,
			Text = text
		};
	}

	private static void RebuildLines()
	{
		if (!_built)
		{
			return;
		}
		int num = Mathf.Max(0, Lines.Count - 8);
		int num2 = Lines.Count - num;
		float num3 = 444f;
		float width = num3 - 22f - 6f;
		float num4 = 8f;
		bool avatarsPending = false;
		for (int i = 0; i < Rows.Count; i++)
		{
			Row row = Rows[i];
			if (i >= num2)
			{
				row.Rect.gameObject.SetActive(value: false);
				continue;
			}
			Line line = Lines[num + i];
			string text = Format(line);
			row.Text.text = text;
			float num5 = Mathf.Max(22f, Ui.MeasureHeight(row.Text, text, width));
			Ui.TopLeft(row.Rect, 8f, num4, num3, num5);
			Ui.TopLeft(row.Avatar.rectTransform, 0f, 0f, 22f, 22f);
			Ui.TopLeft(row.Placeholder.rectTransform, 0f, 0f, 22f, 22f);
			Ui.TopLeft(row.Text.rectTransform, 28f, 0f, width, num5);
			row.Author = line.Author;
			Texture2D texture2D = SteamAvatars.Get(row.Author);
			if (texture2D != null)
			{
				row.Avatar.texture = texture2D;
				row.Avatar.gameObject.SetActive(value: true);
				row.Placeholder.gameObject.SetActive(value: false);
				row.NeedsAvatar = false;
			}
			else
			{
				row.Avatar.gameObject.SetActive(value: false);
				row.Placeholder.gameObject.SetActive(value: true);
				row.NeedsAvatar = true;
				avatarsPending = true;
			}
			row.Rect.gameObject.SetActive(value: true);
			num4 += num5 + 4f;
		}
		_avatarsPending = avatarsPending;
		if (Typing)
		{
			_typedRow.gameObject.SetActive(value: true);
			Ui.TopLeft(_typedRow, 8f, num4, num3, _typedHeight);
			num4 += _typedHeight + 4f;
		}
		else
		{
			_typedRow.gameObject.SetActive(value: false);
		}
		float y = ((num2 > 0 || Typing) ? (num4 - 4f + 8f) : 0f);
		_plate.Rect.sizeDelta = new Vector2(460f, y);
	}

	private static void RefreshAvatars()
	{
		if (!_built || !_avatarsPending)
		{
			return;
		}
		bool avatarsPending = false;
		foreach (Row row in Rows)
		{
			if (row.Rect.gameObject.activeSelf && row.NeedsAvatar)
			{
				Texture2D texture2D = SteamAvatars.Get(row.Author);
				if (texture2D != null)
				{
					row.Avatar.texture = texture2D;
					row.Avatar.gameObject.SetActive(value: true);
					row.Placeholder.gameObject.SetActive(value: false);
					row.NeedsAvatar = false;
				}
				else
				{
					avatarsPending = true;
				}
			}
		}
		_avatarsPending = avatarsPending;
	}

	private static void RefreshOffset()
	{
		if (_built)
		{
			float chatBottom = Badge.ChatBottom;
			if (!Mathf.Approximately(chatBottom, _lastInset))
			{
				_lastInset = chatBottom;
				_plate.Rect.anchoredPosition = new Vector2(16f, chatBottom);
			}
		}
	}

	private static void RefreshVisibility()
	{
		if (_built)
		{
			if (UiPreview.Active)
			{
				_lastActivity = Time.unscaledTime;
			}
			float num = ((MpSession.Active || Typing || UiPreview.Active) ? Alpha() : 0f);
			bool flag = num > 0f;
			if (_layer.gameObject.activeSelf != flag)
			{
				_layer.gameObject.SetActive(flag);
			}
			if (flag && !Mathf.Approximately(num, _lastAlpha))
			{
				_lastAlpha = num;
				_group.alpha = num;
			}
		}
	}

	private static void RefreshTyped()
	{
		if (!_built || !Typing)
		{
			return;
		}
		float unscaledTime = Time.unscaledTime;
		if (unscaledTime >= _nextCaretFlip)
		{
			_caretOn = !_caretOn;
			_nextCaretFlip = unscaledTime + 0.5f;
		}
		string text = "> " + Escape(_buffer) + (_caretOn ? "_" : " ");
		if (!(text == _shownTypedText))
		{
			_shownTypedText = text;
			_typedText.text = text;
			string text2 = "> " + Escape(_buffer) + "_";
			float num = Mathf.Max(20f, Mathf.Ceil(Ui.MeasureHeight(_typedText, text2, 444f)));
			if (!Mathf.Approximately(num, _typedHeight))
			{
				_typedHeight = num;
				RebuildLines();
			}
		}
	}

	private static string Format(Line line)
	{
		string text = (line.Self ? "#FF7A2E" : "#F3E6D4");
		return "<color=" + text + ">" + Escape(line.Name) + ":</color> <color=#C2BBB0>" + Escape(line.Text) + "</color>";
	}

	private static string Escape(string text)
	{
		return (text ?? "").Replace("<", "‹").Replace(">", "›");
	}
}
