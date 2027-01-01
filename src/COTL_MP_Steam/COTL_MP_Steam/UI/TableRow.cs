using UnityEngine;

namespace COTL_MP_Steam.UI;

internal readonly struct TableRow(RowStyle style, string[] cells, Color? status = null)
{
	public readonly string[] Cells = cells;

	public readonly RowStyle Style = style;

	public readonly Color? Status = status;
}
