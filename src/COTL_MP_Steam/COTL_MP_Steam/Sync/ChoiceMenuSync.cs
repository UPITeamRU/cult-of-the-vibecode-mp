using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.UI;
using Lamb.UI;
using Lamb.UI.AltarMenu;
using Lamb.UI.FollowerSelect;
using Lamb.UI.Menus.DoctrineChoicesMenu;
using Lamb.UI.Rituals;
using Lamb.UI.SermonWheelOverlay;
using TMPro;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class ChoiceMenuSync
{
	private const int LayerOffset = 20;

	private const float Top = 16f;

	private const float Height = 34f;

	private const float PadX = 18f;

	private static UIMenuBase _menu;

	private static byte _sent;

	private static byte _peerKind;

	private static string _shown = "";

	private static RectTransform _layer;

	private static Plate _plate;

	private static TextMeshProUGUI _text;

	public static bool PeerChoosing
	{
		get
		{
			if (MpSession.Connected)
			{
				return _peerKind != 0;
			}
			return false;
		}
	}

	public static void Register()
	{
		MpSession.Register(MsgId.ChoiceMenu, OnChoiceMenu);
		MpSession.OnStopped += () =>
		{
			_menu = null;
			_sent = 0;
			_peerKind = 0;
			Refresh();
		};
	}

	public static void LocalShown(UIMenuBase menu)
	{
		if (MpSession.Connected && !((Object)(object)menu == null) && _menu == null && !RitualSync.Replaying && !RitualSync.ReplayActive && !InteractSync.Replaying && !ConversationSync.Replaying)
		{
			byte b = KindOf(menu);
			if (b != 0)
			{
				_menu = menu;
				Announce(b);
			}
		}
	}

	public static void LocalHidden(UIMenuBase menu)
	{
		if (!((Object)(object)menu == null) && !((Object)(object)menu != (Object)(object)_menu))
		{
			_menu = null;
			Announce(0);
		}
	}

	public static void Update()
	{
		if (_menu != null && ((Object)(object)_menu == null || !UIMenuBase.ActiveMenus.Contains(_menu)))
		{
			_menu = null;
			Announce(0);
		}
		Refresh();
	}

	private static byte KindOf(UIMenuBase menu)
	{
		if (menu is UIAltarMenuController)
		{
			return 1;
		}
		if (menu is UISermonWheelController)
		{
			return 2;
		}
		if (menu is UIFollowerSelectMenuController)
		{
			return 3;
		}
		if (menu is UIDoctrineChoicesMenuController)
		{
			return 4;
		}
		if (menu is UIRitualsMenuController)
		{
			return 5;
		}
		if (menu is UIPlayerUpgradesMenuController)
		{
			return 6;
		}
		return 0;
	}

	private static string KeyOf(byte kind)
	{
		return kind switch
		{
			1 => "MP/Choosing/Altar", 
			2 => "MP/Choosing/Sermon", 
			3 => "MP/Choosing/Follower", 
			4 => "MP/Choosing/Doctrine", 
			5 => "MP/Choosing/Ritual", 
			6 => "MP/Choosing/Upgrade", 
			_ => null, 
		};
	}

	private static void Announce(byte kind)
	{
		if (_sent != kind)
		{
			_sent = kind;
			MpSession.Send(MsgId.ChoiceMenu, (NetWriter w) =>
			{
				w.WriteByte(kind);
			}, reliable: true);
			MpLog.Info((kind == 0) ? ("choice menu closed; told " + MpSession.PeerName) : $"choice menu {kind} opened; told {MpSession.PeerName}");
		}
	}

	private static void OnChoiceMenu(NetReader reader)
	{
		_peerKind = reader.ReadByte();
		Refresh();
	}

	private static void Refresh()
	{
		string text = (MpSession.Connected ? KeyOf(_peerKind) : null);
		string text2 = ((text == null) ? "" : Lang.Get(text, MpSession.PeerName));
		if (text2 == _shown)
		{
			return;
		}
		_shown = text2;
		if (text2.Length == 0)
		{
			if (_plate != null)
			{
				_plate.Rect.gameObject.SetActive(value: false);
			}
			return;
		}
		if (_plate == null)
		{
			Build();
		}
		_text.text = text2;
		_plate.Rect.sizeDelta = new Vector2(Mathf.Ceil(Ui.Measure(_text, text2).x) + 36f, 34f);
		_plate.Rect.gameObject.SetActive(value: true);
	}

	private static void Build()
	{
		_layer = ModCanvas.CreateLayer("ChoiceMenuNotice", 20);
		_plate = Plate.Create(_layer, "Plate", Palette.Hud, 17);
		Ui.Place(_plate.Rect, new Vector2(0.5f, 1f), new Vector2(0f, -16f));
		_text = Ui.Text(_plate.Rect, "Text", "", 16f, Palette.TextEmph, TextAlignmentOptions.Center);
		_text.overflowMode = TextOverflowModes.Overflow;
		Ui.Stretch(_text.rectTransform);
	}
}
