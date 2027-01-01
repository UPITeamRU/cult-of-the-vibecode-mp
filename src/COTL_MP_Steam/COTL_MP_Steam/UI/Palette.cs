using UnityEngine;

namespace COTL_MP_Steam.UI;

internal static class Palette
{
	public static readonly Color Plate = Rgba(22, 22, 27, 0.96f);

	public static readonly Color PlateHover = Hex(2500142u);

	public static readonly Color PlateBorder = Rgba(243, 230, 212, 0.07f);

	public static readonly Color Surface2 = Hex(1973797u);

	public static readonly Color Field = Hex(1447451u);

	public static readonly Color FieldHover = Hex(2763315u);

	public static readonly Color Button = Hex(2763315u);

	public static readonly Color ButtonHover = Hex(3421246u);

	public static readonly Color Hud = Rgba(15, 15, 19, 0.88f);

	public static readonly Color Chat = Rgba(15, 15, 19, 0.8f);

	public static readonly Color Dim = Rgba(6, 3, 1, 0.55f);

	public static readonly Color Text = Hex(12762032u);

	public static readonly Color TextSoft = Hex(11051416u);

	public static readonly Color TextEmph = Hex(15984340u);

	public static readonly Color Heading = Hex(15984340u);

	public static readonly Color Muted = Hex(9670022u);

	public static readonly Color Faint = Hex(8354420u);

	public static readonly Color Disabled = Hex(7038817u);

	public static readonly Color White = Color.white;

	public static readonly Color Rule = Rgba(243, 230, 212, 0.1f);

	public static readonly Color HeaderRule = Rgba(243, 230, 212, 0.13f);

	public static readonly Color RowRule = Rgba(243, 230, 212, 0.05f);

	public static readonly Color Tint1 = Rgba(243, 230, 212, 0.06f);

	public static readonly Color Tint2 = Rgba(243, 230, 212, 0.09f);

	public static readonly Color HeadBg = Rgba(243, 230, 212, 0.035f);

	public static readonly Color FootBg = new Color(0f, 0f, 0f, 0.22f);

	public static readonly Color RowAlt = Rgba(243, 230, 212, 0.025f);

	public static readonly Color StepBg = Rgba(243, 230, 212, 0.08f);

	public static readonly Color StepDoneBg = Rgba(92, 194, 138, 0.16f);

	public static readonly Color Ok = Hex(6079114u);

	public static readonly Color Warn = Hex(15909198u);

	public static readonly Color Bad = Hex(15749230u);

	public static readonly Color BadSoft = Hex(16092064u);

	public static readonly Color Info = Hex(5941734u);

	public static readonly Color Accent = Hex(16742958u);

	public static readonly Color AccentLight = Hex(16765562u);

	public static readonly Color AccentMid = Hex(16757575u);

	public static readonly Color AccentDark = Hex(13187602u);

	public static readonly Color AccentSoft = Rgba(255, 122, 46, 0.15f);

	public static readonly Color OnAccent = Hex(1706756u);

	public static readonly Color Red = Hex(15749230u);

	public static readonly Color Blue = Hex(5941734u);

	public static readonly Color BlueDark = Hex(3833784u);

	public static readonly Color Green = Hex(6079114u);

	public static readonly Color GreenDark = Hex(4034402u);

	public static readonly Color TintBad = Rgba(240, 80, 110, 0.1f);

	public static readonly Color TintWarn = Rgba(242, 193, 78, 0.08f);

	public static readonly Color TintInfo = Rgba(90, 169, 230, 0.08f);

	public static readonly Color FillBad = Rgba(240, 80, 110, 0.18f);

	public static readonly Color FillWarn = Rgba(242, 193, 78, 0.16f);

	public static readonly Color FillInfo = Rgba(90, 169, 230, 0.18f);

	public static readonly Color FillOk = Rgba(92, 194, 138, 0.18f);

	public static readonly Color SummaryBad = Rgba(240, 80, 110, 0.11f);

	public static readonly Color SummaryWarn = Rgba(242, 193, 78, 0.09f);

	public static readonly Color SummaryInfo = Rgba(90, 169, 230, 0.1f);

	public static readonly Color SummaryOk = Rgba(92, 194, 138, 0.1f);

	public static readonly Color Track = Hex(855313u);

	public static readonly Color ScrollTrack = Rgba(243, 230, 212, 0.06f);

	public static Color Hex(uint rgb, float alpha = 1f)
	{
		return new Color((float)((rgb >> 16) & 0xFF) / 255f, (float)((rgb >> 8) & 0xFF) / 255f, (float)(rgb & 0xFF) / 255f, alpha);
	}

	public static Color Rgba(int r, int g, int b, float alpha)
	{
		return new Color((float)r / 255f, (float)g / 255f, (float)b / 255f, alpha);
	}

	public static Color WithAlpha(Color colour, float alpha)
	{
		return new Color(colour.r, colour.g, colour.b, alpha);
	}

	public static string Html(Color colour)
	{
		return "#" + ColorUtility.ToHtmlStringRGBA(colour);
	}

	public static Color AccentOf(Tone tone)
	{
		return tone switch
		{
			Tone.Bad => Red, 
			Tone.Warn => Accent, 
			Tone.Info => Blue, 
			Tone.Ok => Green, 
			_ => Rule, 
		};
	}

	public static Color StatusOf(Tone tone)
	{
		return tone switch
		{
			Tone.Bad => Bad, 
			Tone.Warn => Warn, 
			Tone.Info => Info, 
			Tone.Ok => Ok, 
			_ => Text, 
		};
	}

	public static Color TintOf(Tone tone)
	{
		return tone switch
		{
			Tone.Bad => TintBad, 
			Tone.Warn => TintWarn, 
			Tone.Info => TintInfo, 
			_ => Color.clear, 
		};
	}

	public static Color FillOf(Tone tone)
	{
		return tone switch
		{
			Tone.Bad => FillBad, 
			Tone.Warn => FillWarn, 
			Tone.Info => FillInfo, 
			Tone.Ok => FillOk, 
			_ => Tint1, 
		};
	}

	public static Color SummaryOf(Tone tone)
	{
		return tone switch
		{
			Tone.Bad => SummaryBad, 
			Tone.Warn => SummaryWarn, 
			Tone.Info => SummaryInfo, 
			Tone.Ok => SummaryOk, 
			_ => Tint1, 
		};
	}
}
