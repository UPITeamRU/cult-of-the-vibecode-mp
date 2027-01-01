using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal sealed class Plate
{
	private readonly int _radius;

	private readonly List<Image> _shadows = new List<Image>();

	public RectTransform Rect { get; }

	public RectTransform Content { get; }

	public Image Fill { get; }

	public Elevation Elevation { get; private set; } = (Elevation)(-1);

	private Plate(RectTransform rect, Image fill, RectTransform content, int radius)
	{
		Rect = rect;
		Fill = fill;
		Content = content;
		_radius = radius;
	}

	public static Plate Create(Transform parent, string name, Color fill, int radius = 12, bool raycast = false, Elevation elevation = Elevation.Flat, bool clip = false, bool edge = false)
	{
		RectTransform rectTransform = Ui.Node(parent, name);
		if (edge)
		{
			Image image = Ui.Solid(rectTransform, "Edge", Color.white, Ui.RoundedSprite(radius));
			Ui.Stretch(image.rectTransform, 0f, -3f);
			image.gameObject.AddComponent<Mask>().showMaskGraphic = false;
			Ui.Band(Ui.Solid(image.rectTransform, "Gradient", Color.white, Ui.EdgeSprite).rectTransform, 0f, 3f + (float)radius);
		}
		Image image2 = Ui.Solid(rectTransform, "Fill", fill, Ui.RoundedSprite(radius), raycast);
		Ui.Stretch(image2.rectTransform);
		if (clip | edge)
		{
			image2.gameObject.AddComponent<Mask>().showMaskGraphic = true;
		}
		Plate plate = new Plate(rectTransform, image2, (clip | edge) ? image2.rectTransform : rectTransform, radius);
		plate.SetElevation(elevation);
		return plate;
	}

	public void SetFill(Color fill)
	{
		if (Fill.color != fill)
		{
			Fill.color = fill;
		}
	}

	public void SetElevation(Elevation elevation)
	{
		if (Elevation == elevation)
		{
			return;
		}
		Elevation = elevation;
		foreach (Image shadow in _shadows)
		{
			Ui.Destroy(shadow);
		}
		_shadows.Clear();
		Shade[] array = Ui.ShadesOf(elevation);
		for (int i = 0; i < array.Length; i++)
		{
			Shade shade = array[i];
			int radius = Mathf.Max(0, _radius + shade.Spread);
			Image image = Ui.Solid(Rect, "Shadow", shade.Colour, Ui.ShadowSprite(radius, shade.Blur));
			image.transform.SetSiblingIndex(i);
			int num = Ui.ShadowExtent(shade.Blur) + shade.Spread;
			Ui.Stretch(image.rectTransform, -num, (float)(-num) + shade.Y, -num, (float)(-num) - shade.Y);
			_shadows.Add(image);
		}
	}
}
