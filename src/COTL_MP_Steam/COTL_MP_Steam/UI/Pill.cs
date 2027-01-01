using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal sealed class Pill
{
	public const float Height = 32f;

	private const float PadX = 14f;

	private readonly Plate _plate;

	public RectTransform Rect { get; }

	public TextMeshProUGUI Label { get; }

	public LayoutElement Layout { get; }

	public Tone Tone { get; private set; }

	public float Width => Layout.preferredWidth;

	private Pill(Plate plate, TextMeshProUGUI label, LayoutElement layout)
	{
		_plate = plate;
		Rect = plate.Rect;
		Label = label;
		Layout = layout;
	}

	public static Pill Create(Transform parent, string name, Tone tone, string text)
	{
		Plate plate = Plate.Create(parent, name, Color.clear, 16);
		TextMeshProUGUI textMeshProUGUI = Ui.Text(plate.Rect, "Label", "", 14f, Color.white, TextAlignmentOptions.Center);
		textMeshProUGUI.overflowMode = TextOverflowModes.Overflow;
		textMeshProUGUI.characterSpacing = 5f;
		textMeshProUGUI.fontStyle = FontStyles.Bold;
		Ui.Stretch(textMeshProUGUI.rectTransform);
		Pill pill = new Pill(plate, textMeshProUGUI, Ui.Fixed(plate.Rect, 0f, 32f));
		pill.Tone = (Tone)(-1);
		pill.Set(tone, text);
		return pill;
	}

	public void Set(Tone tone, string text)
	{
		text = (text ?? "").ToUpperInvariant();
		if (Label.text != text)
		{
			Label.text = text;
			float num = Mathf.Ceil(Ui.Measure(Label, text).x) + 28f;
			Layout.preferredWidth = num;
			Layout.minWidth = num;
			Rect.sizeDelta = new Vector2(num, 32f);
		}
		if (Tone != tone)
		{
			Tone = tone;
			_plate.SetFill(Palette.FillOf(tone));
			Label.color = Palette.StatusOf(tone);
		}
	}
}
