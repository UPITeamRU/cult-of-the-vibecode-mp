using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal sealed class Chip
{
	public const float Height = 32f;

	private const float PadX = 12f;

	private readonly Plate _plate;

	private Tone? _tone;

	public RectTransform Rect { get; }

	public TextMeshProUGUI Label { get; }

	public LayoutElement Layout { get; }

	public float Width => Layout.preferredWidth;

	private Chip(Plate plate, TextMeshProUGUI label, LayoutElement layout)
	{
		_plate = plate;
		Rect = plate.Rect;
		Label = label;
		Layout = layout;
	}

	public static Chip Create(Transform parent, string name, string richText, bool bad = false)
	{
		return Create(parent, name, richText, (!bad) ? Tone.Neutral : Tone.Bad);
	}

	public static Chip Create(Transform parent, string name, string richText, Tone tone)
	{
		Plate plate = Plate.Create(parent, name, Color.clear, 16);
		TextMeshProUGUI textMeshProUGUI = Ui.Text(plate.Rect, "Label", "", 15f, Palette.Text, TextAlignmentOptions.Center, wrap: false, rich: true);
		textMeshProUGUI.overflowMode = TextOverflowModes.Overflow;
		Ui.Stretch(textMeshProUGUI.rectTransform);
		Chip chip = new Chip(plate, textMeshProUGUI, Ui.Fixed(plate.Rect, 0f, 32f));
		chip.Set(richText, tone);
		return chip;
	}

	public void Set(string richText, bool bad)
	{
		Set(richText, (!bad) ? Tone.Neutral : Tone.Bad);
	}

	public void Set(string richText, Tone tone)
	{
		if (richText == null)
		{
			richText = "";
		}
		if (Label.text != richText)
		{
			Label.text = richText;
			float num = Mathf.Ceil(Ui.Measure(Label, richText).x) + 24f;
			Layout.preferredWidth = num;
			Layout.minWidth = num;
			Rect.sizeDelta = new Vector2(num, 32f);
		}
		if (_tone != tone)
		{
			_tone = tone;
			_plate.SetFill((tone == Tone.Bad) ? Palette.FillBad : Palette.Tint1);
		}
	}

	public void Paint(Color fill)
	{
		_tone = null;
		_plate.SetFill(fill);
	}
}
