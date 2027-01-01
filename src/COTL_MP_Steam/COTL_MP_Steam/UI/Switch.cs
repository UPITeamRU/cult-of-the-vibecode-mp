using System;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal sealed class Switch
{
	public const float Width = 46f;

	public const float Height = 26f;

	private const float Knob = 20f;

	private const float Inset = 3f;

	private readonly Plate _track;

	private readonly Image _knob;

	private readonly Button _button;

	private bool _on;

	private bool _hover;

	public RectTransform Rect { get; }

	public bool On
	{
		get
		{
			return _on;
		}
		set
		{
			if (_on != value)
			{
				_on = value;
				Apply();
			}
		}
	}

	private Switch(Plate track, Image knob, Button button)
	{
		_track = track;
		Rect = track.Rect;
		_knob = knob;
		_button = button;
	}

	public static Switch Create(Transform parent, string name, bool on, Action<bool> changed)
	{
		Plate plate = Plate.Create(parent, name, Palette.Button, 13, raycast: true);
		plate.Rect.sizeDelta = new Vector2(46f, 26f);
		Image knob = Ui.Solid(plate.Rect, "Knob", Palette.TextEmph, Ui.RoundedSprite(10));
		Button button = plate.Rect.gameObject.AddComponent<Button>();
		button.transition = Selectable.Transition.None;
		button.navigation = new Navigation
		{
			mode = Navigation.Mode.None
		};
		button.targetGraphic = plate.Fill;
		Switch result = new Switch(plate, knob, button)
		{
			_on = on
		};
		button.onClick.AddListener(() =>
		{
			result._on = !result._on;
			result.Apply();
			changed?.Invoke(result._on);
		});
		plate.Rect.gameObject.AddComponent<HoverRelay>().Changed = (bool hover) =>
		{
			result._hover = hover;
			result.Apply();
		};
		result.Apply();
		return result;
	}

	private void Apply()
	{
		Color fill;
		if (_on)
		{
			fill = Palette.Accent;
		}
		else
		{
			fill = (_hover ? Palette.ButtonHover : Palette.Button);
		}
		if (_on && _hover)
		{
			fill = Color.Lerp(Palette.Accent, Palette.AccentLight, 0.25f);
		}
		_track.SetFill(fill);
		_knob.color = (_on ? Palette.OnAccent : Palette.TextSoft);
		Ui.Place(_knob.rectTransform, new Vector2(0f, 0.5f), new Vector2(_on ? 23f : 3f, 0f), new Vector2(20f, 20f));
	}
}
