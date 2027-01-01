using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal sealed class ProgressBar
{
	public const float Height = 8f;

	private float _value = -1f;

	private float _segment = -1f;

	private Color _colour;

	public RectTransform Rect { get; }

	public Image Fill { get; }

	public float Value
	{
		get
		{
			return _value;
		}
		set
		{
			value = Mathf.Clamp01(value);
			if (!(Mathf.Abs(value - _value) < 0.0005f))
			{
				_value = value;
				Fill.fillAmount = value;
			}
		}
	}

	public Color Colour
	{
		get
		{
			return _colour;
		}
		set
		{
			if (!(_colour == value))
			{
				_colour = value;
				Fill.sprite = Ui.BarSprite(value);
			}
		}
	}

	public bool Indeterminate => _segment > 0f;

	private ProgressBar(RectTransform rect, Image fill, Color colour)
	{
		Rect = rect;
		Fill = fill;
		_colour = colour;
	}

	public static ProgressBar Create(Transform parent, string name, Color colour)
	{
		Plate plate = Plate.Create(parent, name, Palette.Track, 4, raycast: false, Elevation.Flat, clip: true);
		Image image = Ui.Solid(plate.Content, "Fill", Color.white, Ui.BarSprite(colour));
		Ui.Stretch(image.rectTransform);
		image.type = Image.Type.Filled;
		image.fillMethod = Image.FillMethod.Horizontal;
		image.fillOrigin = 0;
		image.fillAmount = 0f;
		ProgressBar progressBar = new ProgressBar(plate.Rect, image, colour);
		Ui.Fixed(plate.Rect, 0f, 8f).flexibleWidth = 1f;
		progressBar.Value = 0f;
		return progressBar;
	}

	public void MakeIndeterminate(float segment)
	{
		_segment = Mathf.Clamp(segment, 0.05f, 0.9f);
		Fill.type = Image.Type.Simple;
		RectTransform rectTransform = Fill.rectTransform;
		rectTransform.anchorMin = Vector2.zero;
		rectTransform.anchorMax = new Vector2(_segment, 1f);
		rectTransform.offsetMin = Vector2.zero;
		rectTransform.offsetMax = Vector2.zero;
	}

	public void SetOffset(float position)
	{
		if (_segment <= 0f)
		{
			return;
		}
		RectTransform rectTransform = Fill.rectTransform;
		float num = Mathf.Clamp01(position) * (1f - _segment);
		if (!(Mathf.Abs(rectTransform.anchorMin.x - num) < 0.0005f))
		{
			if (num > rectTransform.anchorMin.x)
			{
				rectTransform.anchorMax = new Vector2(num + _segment, 1f);
				rectTransform.anchorMin = new Vector2(num, 0f);
			}
			else
			{
				rectTransform.anchorMin = new Vector2(num, 0f);
				rectTransform.anchorMax = new Vector2(num + _segment, 1f);
			}
			rectTransform.offsetMin = Vector2.zero;
			rectTransform.offsetMax = Vector2.zero;
		}
	}
}
