namespace COTL_MP_Steam.UI;

internal readonly struct TableColumn(string header, float fraction, bool right = false)
{
	public readonly string Header = header;

	public readonly float Fraction = fraction;

	public readonly bool Right = right;
}
