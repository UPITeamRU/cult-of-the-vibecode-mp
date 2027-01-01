using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal sealed class TextLink
{
	public const float Height = 24f;

	public RectTransform Rect { get; }

	public TextMeshProUGUI Label { get; }

	public float Width => Rect.sizeDelta.x;

	private TextLink(TextMeshProUGUI label)
	{
		Label = label;
		Rect = label.rectTransform;
	}

	public static TextLink Create(Transform parent, string name, string text, Action onClick)
	{
		TextMeshProUGUI label = Ui.Text(parent, name, text, 14f, Palette.Muted, TextAlignmentOptions.Center);
		label.fontStyle = FontStyles.Underline;
		label.overflowMode = TextOverflowModes.Overflow;
		label.raycastTarget = true;
		Button button = label.gameObject.AddComponent<Button>();
		button.transition = Selectable.Transition.None;
		button.navigation = new Navigation
		{
			mode = Navigation.Mode.None
		};
		button.targetGraphic = label;
		if (onClick != null)
		{
			button.onClick.AddListener(() =>
			{
				onClick();
			});
		}
		label.gameObject.AddComponent<HoverRelay>().Changed = (bool hover) =>
		{
			label.color = (hover ? Palette.Text : Palette.Muted);
		};
		TextLink textLink = new TextLink(label);
		textLink.Resize();
		return textLink;
	}

	public void SetLabel(string text)
	{
		if (!(Label.text == text))
		{
			Label.text = text;
			Resize();
		}
	}

	private void Resize()
	{
		Rect.sizeDelta = new Vector2(Mathf.Ceil(Ui.Measure(Label, Label.text).x) + 4f, 24f);
	}
}
