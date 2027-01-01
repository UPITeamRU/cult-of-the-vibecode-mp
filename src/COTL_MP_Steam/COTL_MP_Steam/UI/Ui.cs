using System;
using System.Collections.Generic;
using System.IO;
using I2.Loc;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal static class Ui
{
	public const int Layer = 5;

	private static readonly Shade[] LowShades = new Shade[2]
	{
		new Shade(1f, 2, 0, new Color(0f, 0f, 0f, 0.45f)),
		new Shade(3f, 8, -3, new Color(0f, 0f, 0f, 0.45f))
	};

	private static readonly Shade[] HighShades = new Shade[2]
	{
		new Shade(2f, 6, 0, new Color(0f, 0f, 0f, 0.35f)),
		new Shade(28f, 64, -18, new Color(0f, 0f, 0f, 0.8f))
	};

	private static readonly Shade[] GlowShades = new Shade[1]
	{
		new Shade(6f, 16, -6, Palette.WithAlpha(Palette.Accent, 0.6f))
	};

	private static readonly Dictionary<int, Sprite> Rounded = new Dictionary<int, Sprite>();

	private static readonly Dictionary<int, Sprite> Outlines = new Dictionary<int, Sprite>();

	private static readonly Dictionary<int, Sprite> Shadows = new Dictionary<int, Sprite>();

	private static readonly Dictionary<string, Sprite> Gradients = new Dictionary<string, Sprite>();

	private static readonly List<TMP_Text> PendingHeadings = new List<TMP_Text>();

	private static Sprite _white;

	private static Sprite _fade;

	private static TMP_FontAsset _headingFont;

	private static bool _headingRequested;

	private static TMP_FontAsset _sans;

	private static TMP_FontAsset _sansHeading;

	private static bool _sansTried;

	public static Sprite WhiteSprite
	{
		get
		{
			if (!(_white != null))
			{
				return _white = MakeWhite();
			}
			return _white;
		}
	}

	public static Sprite FadeSprite
	{
		get
		{
			if (!(_fade != null))
			{
				return _fade = MakeFade();
			}
			return _fade;
		}
	}

	public static Sprite EdgeSprite => GradientSprite(new Color[4]
	{
		Palette.AccentLight,
		Palette.AccentMid,
		Palette.Accent,
		Palette.AccentDark
	}, new float[4] { 0f, 0.35f, 0.65f, 1f });

	public static TMP_FontAsset BodyFont
	{
		get
		{
			LoadSans();
			if (!(_sans != null))
			{
				return TMP_Settings.defaultFontAsset;
			}
			return _sans;
		}
	}

	public static Sprite RoundedSprite(int radius = 12)
	{
		if (!Rounded.TryGetValue(radius, out var value) || !(value != null))
		{
			return Rounded[radius] = MakeRounded(radius, 0f);
		}
		return value;
	}

	public static Sprite OutlineSprite(int radius = 12)
	{
		if (!Outlines.TryGetValue(radius, out var value) || !(value != null))
		{
			return Outlines[radius] = MakeRounded(radius, 1f);
		}
		return value;
	}

	public static Sprite BarSprite(Color colour)
	{
		if (colour == Palette.Accent)
		{
			return GradientSprite(new Color[3]
			{
				Palette.AccentDark,
				Palette.Accent,
				Palette.AccentLight
			}, new float[3] { 0f, 0.6f, 1f });
		}
		if (colour == Palette.Green)
		{
			return GradientSprite(new Color[2]
			{
				Palette.GreenDark,
				Palette.Green
			}, new float[2] { 0f, 1f });
		}
		if (colour == Palette.Blue)
		{
			return GradientSprite(new Color[2]
			{
				Palette.BlueDark,
				Palette.Blue
			}, new float[2] { 0f, 1f });
		}
		Color color = new Color(colour.r * 0.8f, colour.g * 0.8f, colour.b * 0.8f, 1f);
		return GradientSprite(new Color[2]
		{
			color,
			Palette.WithAlpha(colour, 1f)
		}, new float[2] { 0f, 1f });
	}

	public static Shade[] ShadesOf(Elevation elevation)
	{
		return elevation switch
		{
			Elevation.Low => LowShades, 
			Elevation.High => HighShades, 
			Elevation.Glow => GlowShades, 
			_ => Array.Empty<Shade>(), 
		};
	}

	public static int ShadowExtent(int blur)
	{
		return Mathf.CeilToInt((float)blur * 1.5f);
	}

	public static Sprite ShadowSprite(int radius, int blur)
	{
		int key = radius * 1000 + blur;
		if (!Shadows.TryGetValue(key, out var value) || !(value != null))
		{
			return Shadows[key] = MakeShadow(radius, blur);
		}
		return value;
	}

	private static Texture2D NewTexture(int width, int height)
	{
		return new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false)
		{
			hideFlags = HideFlags.HideAndDontSave,
			wrapMode = TextureWrapMode.Clamp,
			filterMode = FilterMode.Bilinear
		};
	}

	private static Sprite Finish(Texture2D texture, Vector4 border, string name)
	{
		Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f, 0u, SpriteMeshType.FullRect, border);
		sprite.name = name;
		sprite.hideFlags = HideFlags.HideAndDontSave;
		return sprite;
	}

	private static float RoundedDistance(float x, float y, float centre, float half, float radius)
	{
		float num = half - radius;
		float a = Mathf.Abs(x - centre) - num;
		float num2 = Mathf.Abs(y - centre) - num;
		return Mathf.Sqrt(Mathf.Max(a, 0f) * Mathf.Max(a, 0f) + Mathf.Max(num2, 0f) * Mathf.Max(num2, 0f)) + Mathf.Min(Mathf.Max(a, num2), 0f) - radius;
	}

	private static Sprite MakeRounded(int radius, float ring)
	{
		int num = Mathf.Max(8, radius * 4);
		Texture2D texture2D = NewTexture(num, num);
		Color32[] array = new Color32[num * num];
		float num2 = (float)num * 0.5f;
		for (int i = 0; i < num; i++)
		{
			for (int j = 0; j < num; j++)
			{
				float num3 = RoundedDistance((float)j + 0.5f, (float)i + 0.5f, num2, num2, radius);
				float num4 = Mathf.Clamp01(0.5f - num3);
				if (ring > 0f)
				{
					num4 *= Mathf.Clamp01(num3 + ring + 0.5f);
				}
				array[i * num + j] = new Color32(byte.MaxValue, byte.MaxValue, byte.MaxValue, (byte)(num4 * 255f));
			}
		}
		texture2D.SetPixels32(array);
		texture2D.Apply();
		return Finish(texture2D, new Vector4(radius, radius, radius, radius), (ring > 0f) ? $"MpOutline{radius}" : $"MpRounded{radius}");
	}

	private static Sprite MakeShadow(int radius, int blur)
	{
		int num = ShadowExtent(blur) + radius + 2;
		int num2 = num * 2;
		float num3 = Mathf.Max(0.5f, (float)blur * 0.5f);
		Texture2D texture2D = NewTexture(num2, num2);
		Color32[] array = new Color32[num2 * num2];
		for (int i = 0; i < num2; i++)
		{
			for (int j = 0; j < num2; j++)
			{
				float num4 = RoundedDistance((float)j + 0.5f, (float)i + 0.5f, num, (float)radius + 2f, radius);
				float num5 = 1f / (1f + Mathf.Exp(1.702f * num4 / num3));
				array[i * num2 + j] = new Color32(byte.MaxValue, byte.MaxValue, byte.MaxValue, (byte)(num5 * 255f));
			}
		}
		texture2D.SetPixels32(array);
		texture2D.Apply();
		return Finish(texture2D, new Vector4(num, num, num, num), $"MpShadow{radius}x{blur}");
	}

	private static Sprite GradientSprite(Color[] stops, float[] at)
	{
		string key = string.Join(",", Array.ConvertAll(stops, Palette.Html));
		if (Gradients.TryGetValue(key, out var value) && value != null)
		{
			return value;
		}
		Texture2D texture2D = NewTexture(128, 1);
		Color32[] array = new Color32[128];
		for (int i = 0; i < 128; i++)
		{
			float num = ((float)i + 0.5f) / 128f;
			int j;
			for (j = 1; j < at.Length - 1 && num > at[j]; j++)
			{
			}
			float num2 = Mathf.Max(0.0001f, at[j] - at[j - 1]);
			array[i] = Color.Lerp(stops[j - 1], stops[j], Mathf.Clamp01((num - at[j - 1]) / num2));
		}
		texture2D.SetPixels32(array);
		texture2D.Apply();
		return Gradients[key] = Finish(texture2D, Vector4.zero, "MpGradient");
	}

	private static Sprite MakeWhite()
	{
		Texture2D texture2D = NewTexture(4, 4);
		Color32[] array = new Color32[16];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = new Color32(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
		}
		texture2D.SetPixels32(array);
		texture2D.Apply();
		return Finish(texture2D, Vector4.zero, "MpWhite");
	}

	private static Sprite MakeFade()
	{
		Texture2D texture2D = NewTexture(1, 32);
		Color32[] array = new Color32[32];
		for (int i = 0; i < 32; i++)
		{
			array[i] = new Color32(byte.MaxValue, byte.MaxValue, byte.MaxValue, (byte)(255f * (1f - ((float)i + 0.5f) / 32f)));
		}
		texture2D.SetPixels32(array);
		texture2D.Apply();
		return Finish(texture2D, Vector4.zero, "MpFade");
	}

	public static RectTransform Node(Transform parent, string name)
	{
		RectTransform rectTransform = (RectTransform)new GameObject(name, typeof(RectTransform))
		{
			layer = 5
		}.transform;
		rectTransform.SetParent(parent, worldPositionStays: false);
		return rectTransform;
	}

	public static void Stretch(RectTransform rect, float left = 0f, float top = 0f, float right = 0f, float bottom = 0f)
	{
		rect.anchorMin = Vector2.zero;
		rect.anchorMax = Vector2.one;
		rect.pivot = new Vector2(0.5f, 0.5f);
		rect.offsetMin = new Vector2(left, bottom);
		rect.offsetMax = new Vector2(0f - right, 0f - top);
	}

	public static void Place(RectTransform rect, Vector2 anchor, Vector2 position)
	{
		rect.anchorMin = anchor;
		rect.anchorMax = anchor;
		rect.pivot = anchor;
		rect.anchoredPosition = position;
	}

	public static void Place(RectTransform rect, Vector2 anchor, Vector2 position, Vector2 size)
	{
		Place(rect, anchor, position);
		rect.sizeDelta = size;
	}

	public static void TopLeft(RectTransform rect, float x, float y, float width, float height)
	{
		Place(rect, new Vector2(0f, 1f), new Vector2(x, 0f - y), new Vector2(width, height));
	}

	public static void Band(RectTransform rect, float top, float height, float left = 0f, float right = 0f)
	{
		rect.anchorMin = new Vector2(0f, 1f);
		rect.anchorMax = new Vector2(1f, 1f);
		rect.pivot = new Vector2(0.5f, 1f);
		rect.offsetMin = new Vector2(left, 0f - top - height);
		rect.offsetMax = new Vector2(0f - right, 0f - top);
	}

	public static Image Solid(Transform parent, string name, Color colour, Sprite sprite = null, bool raycast = false)
	{
		Image image = Node(parent, name).gameObject.AddComponent<Image>();
		image.sprite = ((sprite != null) ? sprite : WhiteSprite);
		image.type = ((image.sprite.border != Vector4.zero) ? Image.Type.Sliced : Image.Type.Simple);
		image.color = colour;
		image.raycastTarget = raycast;
		return image;
	}

	public static Image Backdrop(Transform parent, string name, Color colour)
	{
		Image image = Solid(parent, name, colour);
		Stretch(image.rectTransform);
		image.transform.SetAsFirstSibling();
		return image;
	}

	public static Image Rule(Transform parent, string name, Color colour, bool bottom = true, float thickness = 1f)
	{
		Image image = Solid(parent, name, colour);
		RectTransform rectTransform = image.rectTransform;
		float y = (bottom ? 0f : 1f);
		rectTransform.anchorMin = new Vector2(0f, y);
		rectTransform.anchorMax = new Vector2(1f, y);
		rectTransform.pivot = new Vector2(0.5f, y);
		rectTransform.offsetMin = new Vector2(0f, bottom ? 0f : (0f - thickness));
		rectTransform.offsetMax = new Vector2(0f, bottom ? thickness : 0f);
		return image;
	}

	public static Image VerticalRule(Transform parent, string name, Color colour, float thickness = 4f)
	{
		Image image = Solid(parent, name, colour);
		RectTransform rectTransform = image.rectTransform;
		rectTransform.anchorMin = Vector2.zero;
		rectTransform.anchorMax = new Vector2(0f, 1f);
		rectTransform.pivot = new Vector2(0f, 0.5f);
		rectTransform.offsetMin = Vector2.zero;
		rectTransform.offsetMax = new Vector2(thickness, 0f);
		return image;
	}

	private static void LoadSans()
	{
		if (_sansTried)
		{
			return;
		}
		_sansTried = true;
		string[] pathsToOSFonts;
		try
		{
			pathsToOSFonts = Font.GetPathsToOSFonts();
		}
		catch (Exception ex)
		{
			MpLog.Warn("UI font: listing system fonts failed: " + ex.Message);
			return;
		}
		_sans = SystemFont(pathsToOSFonts, "segoeui.ttf");
		if (_sans == null)
		{
			MpLog.Info("UI font: Segoe UI not found, using the game font");
			return;
		}
		_sansHeading = SystemFont(pathsToOSFonts, "seguisb.ttf") ?? SystemFont(pathsToOSFonts, "segoeuib.ttf");
		TMP_FontAsset tMP_FontAsset = SystemFont(pathsToOSFonts, "seguisym.ttf");
		if (tMP_FontAsset != null)
		{
			_sans.fallbackFontAssetTable.Insert(0, tMP_FontAsset);
			_sansHeading?.fallbackFontAssetTable.Insert(0, tMP_FontAsset);
		}
		if (_sansHeading != null && _sans.fontWeightTable != null && _sans.fontWeightTable.Length > 7)
		{
			_sans.fontWeightTable[6].regularTypeface = _sansHeading;
			_sans.fontWeightTable[7].regularTypeface = _sansHeading;
		}
		MpLog.Info("UI font: Segoe UI, heading " + ((_sansHeading != null) ? _sansHeading.name : "synthetic bold"));
	}

	private static TMP_FontAsset SystemFont(string[] paths, string file)
	{
		string text = Array.Find(paths, (string p) => string.Equals(Path.GetFileName(p), file, StringComparison.OrdinalIgnoreCase));
		if (text == null)
		{
			return null;
		}
		try
		{
			TMP_FontAsset tMP_FontAsset = TMP_FontAsset.CreateFontAsset(new Font(text)
			{
				hideFlags = HideFlags.HideAndDontSave
			});
			if (tMP_FontAsset == null)
			{
				return null;
			}
			tMP_FontAsset.name = "Mp " + file;
			tMP_FontAsset.hideFlags = HideFlags.HideAndDontSave;
			tMP_FontAsset.isMultiAtlasTexturesEnabled = true;
			if (tMP_FontAsset.material != null)
			{
				tMP_FontAsset.material.hideFlags = HideFlags.HideAndDontSave;
			}
			if (tMP_FontAsset.atlasTextures != null)
			{
				Texture2D[] atlasTextures = tMP_FontAsset.atlasTextures;
				foreach (Texture2D texture2D in atlasTextures)
				{
					if (texture2D != null)
					{
						texture2D.hideFlags = HideFlags.HideAndDontSave;
					}
				}
			}
			TMP_FontAsset defaultFontAsset = TMP_Settings.defaultFontAsset;
			tMP_FontAsset.fallbackFontAssetTable = new List<TMP_FontAsset>();
			if (defaultFontAsset != null)
			{
				tMP_FontAsset.fallbackFontAssetTable.Add(defaultFontAsset);
			}
			return tMP_FontAsset;
		}
		catch (Exception ex)
		{
			MpLog.Warn("UI font: " + file + " failed: " + ex.Message);
			return null;
		}
	}

	public static TextMeshProUGUI Text(Transform parent, string name, string text, float size, Color colour, TextAlignmentOptions alignment = TextAlignmentOptions.MidlineLeft, bool wrap = false, bool rich = false)
	{
		TextMeshProUGUI textMeshProUGUI = Node(parent, name).gameObject.AddComponent<TextMeshProUGUI>();
		TMP_FontAsset bodyFont = BodyFont;
		if (bodyFont != null)
		{
			textMeshProUGUI.font = bodyFont;
		}
		textMeshProUGUI.fontSize = size;
		textMeshProUGUI.color = colour;
		textMeshProUGUI.alignment = alignment;
		textMeshProUGUI.raycastTarget = false;
		textMeshProUGUI.richText = rich;
		textMeshProUGUI.margin = Vector4.zero;
		textMeshProUGUI.enableWordWrapping = wrap;
		textMeshProUGUI.overflowMode = ((!wrap) ? TextOverflowModes.Ellipsis : TextOverflowModes.Overflow);
		textMeshProUGUI.text = text ?? "";
		return textMeshProUGUI;
	}

	public static void Ellipsis(TMP_Text label)
	{
		label.enableWordWrapping = false;
		label.overflowMode = TextOverflowModes.Ellipsis;
	}

	public static TextMeshProUGUI Heading(Transform parent, string name, string text, float size, Color colour, TextAlignmentOptions alignment = TextAlignmentOptions.MidlineLeft)
	{
		TextMeshProUGUI textMeshProUGUI = Text(parent, name, text, size, colour, alignment);
		UseHeadingFont(textMeshProUGUI);
		return textMeshProUGUI;
	}

	public static void UseHeadingFont(TMP_Text label)
	{
		if (label == null)
		{
			return;
		}
		LoadSans();
		if (_sans != null)
		{
			if (_sansHeading != null)
			{
				label.font = _sansHeading;
			}
			else
			{
				label.fontStyle |= FontStyles.Bold;
			}
			return;
		}
		if (_headingFont != null)
		{
			label.font = _headingFont;
			return;
		}
		PendingHeadings.Add(label);
		if (_headingRequested)
		{
			return;
		}
		_headingRequested = true;
		try
		{
			LocalizationManager.GetLaptureRegularFont(OnHeadingFont);
		}
		catch
		{
			_headingRequested = false;
		}
	}

	private static void OnHeadingFont(TMP_FontAsset font)
	{
		if (font == null)
		{
			_headingRequested = false;
			return;
		}
		_headingFont = font;
		foreach (TMP_Text pendingHeading in PendingHeadings)
		{
			if (pendingHeading != null)
			{
				pendingHeading.font = font;
			}
		}
		PendingHeadings.Clear();
	}

	public static Vector2 Measure(TMP_Text label, string text)
	{
		return label.GetPreferredValues(text ?? "");
	}

	public static float MeasureHeight(TMP_Text label, string text, float width)
	{
		return label.GetPreferredValues(text ?? "", width, 0f).y;
	}

	public static string Escape(string text)
	{
		return (text ?? "").Replace("<", "‹").Replace(">", "›");
	}

	public static string Colour(string text, Color colour)
	{
		return "<color=" + Palette.Html(colour) + ">" + text + "</color>";
	}

	public static string Size(string text, float size)
	{
		return $"<size={size}>{text}</size>";
	}

	public static HorizontalLayoutGroup HStack(RectTransform rect, float spacing, TextAnchor alignment)
	{
		HorizontalLayoutGroup horizontalLayoutGroup = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
		horizontalLayoutGroup.spacing = spacing;
		horizontalLayoutGroup.childAlignment = alignment;
		horizontalLayoutGroup.childControlWidth = true;
		horizontalLayoutGroup.childControlHeight = true;
		horizontalLayoutGroup.childForceExpandWidth = false;
		horizontalLayoutGroup.childForceExpandHeight = false;
		return horizontalLayoutGroup;
	}

	public static LayoutElement Fixed(Component component, float width, float height)
	{
		LayoutElement layoutElement = component.GetComponent<LayoutElement>();
		if (layoutElement == null)
		{
			layoutElement = component.gameObject.AddComponent<LayoutElement>();
		}
		layoutElement.preferredWidth = width;
		layoutElement.preferredHeight = height;
		layoutElement.minWidth = width;
		layoutElement.minHeight = height;
		layoutElement.flexibleWidth = 0f;
		layoutElement.flexibleHeight = 0f;
		return layoutElement;
	}

	public static void Destroy(Component component)
	{
		if (component != null)
		{
			UnityEngine.Object.Destroy(component.gameObject);
		}
	}
}
