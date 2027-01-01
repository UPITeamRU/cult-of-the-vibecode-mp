using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal sealed class ModButton
{
	public const float Height = 44f;

	private const float PadX = 22f;

	private readonly Plate _plate;

	private bool _hover;

	public RectTransform Rect { get; }

	public Button Button { get; }

	public TextMeshProUGUI Label { get; }

	public LayoutElement Layout { get; }

	public ButtonStyle Style { get; private set; }

	public float Width => Layout.preferredWidth;

	public bool Interactable
	{
		get
		{
			return Button.interactable;
		}
		set
		{
			if (Button.interactable != value)
			{
				Button.interactable = value;
				Apply();
			}
		}
	}

	private ModButton(Plate plate, Button button, TextMeshProUGUI label, LayoutElement layout, ButtonStyle style)
	{
		_plate = plate;
		Rect = plate.Rect;
		Button = button;
		Label = label;
		Layout = layout;
		Style = style;
	}

	public static ModButton Create(Transform parent, string name, string label, ButtonStyle style, Action onClick)
	{
		Plate plate = Plate.Create(parent, name, Color.clear, 8, raycast: true);
		Button button = plate.Rect.gameObject.AddComponent<Button>();
		button.transition = Selectable.Transition.None;
		button.navigation = new Navigation
		{
			mode = Navigation.Mode.None
		};
		button.targetGraphic = plate.Fill;
		if (onClick != null)
		{
			button.onClick.AddListener(() =>
			{
				onClick();
			});
		}
		TextMeshProUGUI textMeshProUGUI = Ui.Text(plate.Rect, "Label", label, 17f, Color.white, TextAlignmentOptions.Center);
		textMeshProUGUI.overflowMode = TextOverflowModes.Overflow;
		Ui.Stretch(textMeshProUGUI.rectTransform);
		LayoutElement layout = Ui.Fixed(plate.Rect, 0f, 44f);
		ModButton modButton = new ModButton(plate, button, textMeshProUGUI, layout, style);
		plate.Rect.gameObject.AddComponent<HoverRelay>().Changed = modButton.OnHover;
		modButton.Apply();
		modButton.Resize();
		return modButton;
	}

	public void SetLabel(string text)
	{
		if (!(Label.text == text))
		{
			Label.text = text;
			Resize();
		}
	}

	public void SetStyle(ButtonStyle style)
	{
		if (Style != style)
		{
			Style = style;
			Apply();
		}
	}

	private void OnHover(bool hover)
	{
		if (_hover != hover)
		{
			_hover = hover;
			Apply();
		}
	}

	private void Resize()
	{
		float num = Mathf.Ceil(Ui.Measure(Label, Label.text).x) + 44f;
		Layout.preferredWidth = num;
		Layout.minWidth = num;
		Rect.sizeDelta = new Vector2(num, 44f);
	}

	private void Apply()
	{
		Elevation elevation = Elevation.Flat;
		bool flag = false;
		Color color;
		Color color2;
		if (!Button.interactable)
		{
			color = Palette.Field;
			color2 = Palette.Disabled;
		}
		else
		{
			switch (Style)
			{
			case ButtonStyle.Primary:
				color = (_hover ? Color.Lerp(Palette.Accent, Palette.AccentLight, 0.25f) : Palette.Accent);
				color2 = Palette.OnAccent;
				elevation = Elevation.Glow;
				flag = true;
				break;
			case ButtonStyle.Danger:
				color = Palette.FillBad;
				color2 = Palette.BadSoft;
				break;
			case ButtonStyle.Restart:
				color = Palette.FillInfo;
				color2 = Palette.Info;
				break;
			default:
				color = (_hover ? Palette.ButtonHover : Palette.Button);
				color2 = Palette.Text;
				elevation = Elevation.Low;
				break;
			}
			bool flag2 = _hover;
			if (flag2)
			{
				ButtonStyle style = Style;
				bool flag3 = (uint)(style - 2) <= 1u;
				flag2 = flag3;
			}
			if (flag2)
			{
				color = Palette.WithAlpha(color, Mathf.Min(1f, color.a + 0.1f));
			}
		}
		_plate.SetFill(color);
		_plate.SetElevation(elevation);
		Label.color = color2;
		FontStyles fontStyles = (flag ? FontStyles.Bold : FontStyles.Normal);
		if (Label.fontStyle != fontStyles)
		{
			Label.fontStyle = fontStyles;
			Resize();
		}
	}
}
