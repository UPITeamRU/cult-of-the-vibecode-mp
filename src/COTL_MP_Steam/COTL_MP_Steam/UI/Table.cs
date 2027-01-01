using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal sealed class Table
{
	private sealed class RowView
	{
		public readonly RectTransform Rect;

		public int Bound = -1;

		private readonly Table _table;

		private readonly Image _tint;

		private readonly TextMeshProUGUI[] _cells;

		public RowView(Table table, int slot)
		{
			_table = table;
			Rect = Ui.Node(table._content, "Row" + slot);
			Ui.Band(Rect, 0f, 34f);
			_tint = Ui.Solid(Rect, "Tint", Color.clear);
			Ui.Stretch(_tint.rectTransform);
			_tint.enabled = false;
			_cells = new TextMeshProUGUI[table._columns.Length];
			for (int i = 0; i < _cells.Length; i++)
			{
				TextMeshProUGUI textMeshProUGUI = Ui.Text(Rect, "C" + i, "", 16f, Palette.Text, table._columns[i].Right ? TextAlignmentOptions.MidlineRight : TextAlignmentOptions.MidlineLeft, wrap: false, rich: true);
				if (i == table.StatusColumn)
				{
					textMeshProUGUI.fontStyle = FontStyles.Bold;
				}
				table.PlaceCell(textMeshProUGUI.rectTransform, i);
				_cells[i] = textMeshProUGUI;
			}
		}

		public void Bind(int index, TableRow row)
		{
			Bound = index;
			Ui.Band(Rect, (float)index * 34f, 34f);
			Color color = TintOf(row.Style);
			if (color.a <= 0f && index % 2 == 1)
			{
				color = Palette.RowAlt;
			}
			_tint.enabled = color.a > 0f;
			if (_tint.enabled)
			{
				_tint.color = color;
			}
			Color color2 = ((row.Style == RowStyle.Match) ? Palette.Muted : Palette.Text);
			Color color3 = row.Status ?? DefaultStatus(row.Style);
			for (int i = 0; i < _cells.Length; i++)
			{
				string text = ((row.Cells != null && i < row.Cells.Length) ? (row.Cells[i] ?? "") : "");
				_cells[i].text = text;
				_cells[i].color = ((i == _table.StatusColumn) ? color3 : color2);
			}
		}
	}

	public const float RowHeight = 34f;

	public const float HeaderHeight = 32f;

	private const float CellPad = 10f;

	private const float Gutter = 14f;

	private const float ScrollbarWidth = 6f;

	private const float FadeHeight = 36f;

	private const float FoldedPadY = 6f;

	private readonly float _width;

	private readonly TableColumn[] _columns;

	private readonly float[] _starts;

	private readonly int _maxVisible;

	private readonly RectTransform _header;

	private readonly RectTransform _viewport;

	private readonly RectTransform _content;

	private readonly ScrollRect _scroll;

	private readonly Scrollbar _scrollbar;

	private readonly Image _handle;

	private readonly Image _fade;

	private readonly RectTransform _folded;

	private readonly TextMeshProUGUI _foldedText;

	private readonly List<RowView> _pool = new List<RowView>();

	private readonly List<TableRow> _rows = new List<TableRow>();

	private int _active;

	private int _first = -1;

	private float _viewportHeight;

	private float _contentHeight;

	public RectTransform Rect { get; }

	public float Height { get; private set; }

	public bool Scrolling { get; private set; }

	public int StatusColumn { get; }

	public int RowCount => _rows.Count;

	public static Table Create(Transform parent, string name, float width, IReadOnlyList<TableColumn> columns, int maxVisibleRows = 0, int statusColumn = -1)
	{
		return new Table(parent, name, width, columns, maxVisibleRows, statusColumn);
	}

	private Table(Transform parent, string name, float width, IReadOnlyList<TableColumn> columns, int maxVisibleRows, int statusColumn)
	{
		_width = width;
		_maxVisible = maxVisibleRows;
		_columns = new TableColumn[columns.Count];
		_starts = new float[columns.Count];
		float num = 0f;
		for (int i = 0; i < columns.Count; i++)
		{
			_columns[i] = columns[i];
			_starts[i] = num;
			num += columns[i].Fraction;
		}
		StatusColumn = ((statusColumn < 0) ? (_columns.Length - 1) : statusColumn);
		Rect = Ui.Node(parent, name);
		Ui.TopLeft(Rect, 0f, 0f, width, 32f);
		_header = Ui.Node(Rect, "Header");
		Ui.Band(_header, 0f, 32f);
		Ui.Backdrop(_header, "Fill", Palette.HeadBg);
		for (int j = 0; j < _columns.Length; j++)
		{
			TextMeshProUGUI textMeshProUGUI = Ui.Text(_header, "H" + j, _columns[j].Header, 13.5f, Palette.Muted, _columns[j].Right ? TextAlignmentOptions.MidlineRight : TextAlignmentOptions.MidlineLeft);
			textMeshProUGUI.fontStyle = FontStyles.Bold | FontStyles.UpperCase;
			textMeshProUGUI.characterSpacing = 4f;
			PlaceCell(textMeshProUGUI.rectTransform, j);
		}
		Image image = Ui.Solid(Rect, "Viewport", Color.clear, null, raycast: true);
		image.canvasRenderer.cullTransparentMesh = true;
		_viewport = image.rectTransform;
		_viewport.anchorMin = Vector2.zero;
		_viewport.anchorMax = Vector2.one;
		_viewport.pivot = new Vector2(0.5f, 1f);
		_viewport.offsetMin = Vector2.zero;
		_viewport.offsetMax = new Vector2(0f, -32f);
		_viewport.gameObject.AddComponent<RectMask2D>();
		_content = Ui.Node(_viewport, "Content");
		Ui.Band(_content, 0f, 0f);
		_folded = Ui.Node(_content, "Folded");
		_foldedText = Ui.Text(_folded, "Text", "", 16f, Palette.Faint, TextAlignmentOptions.TopLeft, wrap: true, rich: true);
		_foldedText.fontStyle = FontStyles.Italic;
		Ui.Stretch(_foldedText.rectTransform, 10f, 6f, 10f, 6f);
		_folded.gameObject.SetActive(value: false);
		_fade = Ui.Solid(Rect, "Fade", Palette.Plate, Ui.FadeSprite);
		RectTransform rectTransform = _fade.rectTransform;
		rectTransform.anchorMin = Vector2.zero;
		rectTransform.anchorMax = new Vector2(1f, 0f);
		rectTransform.pivot = new Vector2(0.5f, 0f);
		rectTransform.offsetMin = Vector2.zero;
		rectTransform.offsetMax = new Vector2(-14f, 36f);
		_fade.enabled = false;
		Image image2 = Ui.Solid(Rect, "Scrollbar", Palette.ScrollTrack, Ui.RoundedSprite(3), raycast: true);
		RectTransform rectTransform2 = image2.rectTransform;
		rectTransform2.anchorMin = new Vector2(1f, 0f);
		rectTransform2.anchorMax = Vector2.one;
		rectTransform2.pivot = new Vector2(1f, 0.5f);
		rectTransform2.offsetMin = new Vector2(-6f, 4f);
		rectTransform2.offsetMax = new Vector2(0f, -36f);
		RectTransform rectTransform3 = Ui.Node(rectTransform2, "Sliding Area");
		Ui.Stretch(rectTransform3);
		_handle = Ui.Solid(rectTransform3, "Handle", Palette.Accent, Ui.RoundedSprite(3), raycast: true);
		Ui.Stretch(_handle.rectTransform);
		_scrollbar = image2.gameObject.AddComponent<Scrollbar>();
		_scrollbar.transition = Selectable.Transition.None;
		_scrollbar.navigation = new Navigation
		{
			mode = Navigation.Mode.None
		};
		_scrollbar.targetGraphic = _handle;
		_scrollbar.handleRect = _handle.rectTransform;
		_scrollbar.direction = Scrollbar.Direction.BottomToTop;
		_scroll = _viewport.gameObject.AddComponent<ScrollRect>();
		_scroll.horizontal = false;
		_scroll.vertical = true;
		_scroll.movementType = ScrollRect.MovementType.Clamped;
		_scroll.inertia = false;
		_scroll.scrollSensitivity = 34f;
		_scroll.viewport = _viewport;
		_scroll.content = _content;
		_scroll.verticalScrollbar = _scrollbar;
		_scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
		_scroll.onValueChanged.AddListener((Vector2 _) =>
		{
			OnScroll();
		});
		SetRows(Array.Empty<TableRow>());
	}

	private void PlaceCell(RectTransform rect, int column)
	{
		rect.anchorMin = new Vector2(_starts[column], 0f);
		rect.anchorMax = new Vector2(_starts[column] + _columns[column].Fraction, 1f);
		rect.pivot = new Vector2(0.5f, 0.5f);
		rect.offsetMin = new Vector2(10f, 0f);
		rect.offsetMax = new Vector2(-10f, 0f);
	}

	public void SetAccent(Color colour)
	{
		if (_handle.color != colour)
		{
			_handle.color = colour;
		}
	}

	public void ScrollToTop()
	{
		_content.anchoredPosition = Vector2.zero;
		OnScroll();
	}

	public void SetRows(IReadOnlyList<TableRow> rows, string folded = null)
	{
		_rows.Clear();
		for (int i = 0; i < rows.Count; i++)
		{
			_rows.Add(rows[i]);
		}
		int count = _rows.Count;
		if (string.IsNullOrEmpty(folded))
		{
			folded = null;
		}
		float num = ((_maxVisible > 0) ? ((float)_maxVisible * 34f) : float.MaxValue);
		float num2 = MeasureFolded(folded, _width);
		float num3 = (float)count * 34f + num2;
		Scrolling = num3 > num + 0.5f;
		if (Scrolling && folded != null)
		{
			num2 = MeasureFolded(folded, _width - 14f);
			num3 = (float)count * 34f + num2;
		}
		_contentHeight = num3;
		_viewportHeight = (Scrolling ? num : num3);
		Height = 32f + _viewportHeight;
		Rect.sizeDelta = new Vector2(_width, Height);
		float right = (Scrolling ? 14f : 0f);
		Ui.Band(_header, 0f, 32f, 0f, right);
		float y = _content.anchoredPosition.y;
		Ui.Band(_content, 0f, num3, 0f, right);
		if (Scrolling)
		{
			_content.anchoredPosition = new Vector2(0f, Mathf.Clamp(y, 0f, num3 - _viewportHeight));
		}
		_scroll.enabled = Scrolling;
		_scrollbar.gameObject.SetActive(Scrolling);
		_folded.gameObject.SetActive(folded != null);
		if (folded != null)
		{
			_foldedText.text = folded;
			Ui.Band(_folded, (float)count * 34f, num2);
		}
		_active = (Scrolling ? Mathf.Min(count, _maxVisible + 2) : count);
		while (_pool.Count < _active)
		{
			_pool.Add(new RowView(this, _pool.Count));
		}
		for (int j = 0; j < _pool.Count; j++)
		{
			_pool[j].Bound = -1;
			bool flag = j < _active;
			if (_pool[j].Rect.gameObject.activeSelf != flag)
			{
				_pool[j].Rect.gameObject.SetActive(flag);
			}
		}
		_first = -1;
		OnScroll();
	}

	public void UpdateRow(int index, TableRow row)
	{
		if (index >= 0 && index < _rows.Count)
		{
			_rows[index] = row;
			if (_active != 0 && index >= _first && index < _first + _active)
			{
				_pool[index % _active].Bind(index, row);
			}
		}
	}

	private float MeasureFolded(string text, float width)
	{
		if (text != null)
		{
			return Mathf.Max(34f, Mathf.Ceil(Ui.MeasureHeight(_foldedText, text, width - 20f)) + 12f);
		}
		return 0f;
	}

	private void OnScroll()
	{
		float num = (Scrolling ? Mathf.Max(0f, _content.anchoredPosition.y) : 0f);
		int num2 = (Scrolling ? Mathf.Clamp(Mathf.FloorToInt(num / 34f), 0, Mathf.Max(0, _rows.Count - _active)) : 0);
		if (num2 != _first && _active > 0)
		{
			_first = num2;
			for (int i = num2; i < num2 + _active; i++)
			{
				RowView rowView = _pool[i % _active];
				if (rowView.Bound != i)
				{
					rowView.Bind(i, _rows[i]);
				}
			}
		}
		bool flag = Scrolling && num < _contentHeight - _viewportHeight - 1f;
		if (_fade.enabled != flag)
		{
			_fade.enabled = flag;
		}
	}

	private static Color DefaultStatus(RowStyle style)
	{
		return style switch
		{
			RowStyle.Problem => Palette.Bad, 
			RowStyle.Action => Palette.Warn, 
			RowStyle.Busy => Palette.AccentLight, 
			RowStyle.Done => Palette.Info, 
			RowStyle.World => Palette.Info, 
			RowStyle.Match => Palette.Ok, 
			_ => Palette.Text, 
		};
	}

	private static Color TintOf(RowStyle style)
	{
		return style switch
		{
			RowStyle.Problem => Palette.TintBad, 
			RowStyle.Action => Palette.TintWarn, 
			RowStyle.Busy => Palette.TintWarn, 
			RowStyle.World => Palette.TintInfo, 
			_ => Color.clear, 
		};
	}
}
