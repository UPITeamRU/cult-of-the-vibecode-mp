using UnityEngine;

namespace COTL_MP_Steam.UI;

internal readonly struct Shade(float y, int blur, int spread, Color colour)
{
	public readonly float Y = y;

	public readonly int Blur = blur;

	public readonly int Spread = spread;

	public readonly Color Colour = colour;
}
