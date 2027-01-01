using System.Linq;
using TMPro;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal sealed class NameTag : MonoBehaviour
{
	private static TMP_FontAsset _font;

	private TextMeshPro _label;

	private string _shown;

	public string Text;

	public bool IsLocal;

	private void Start()
	{
		GameObject gameObject = new GameObject("MP NameTag");
		gameObject.transform.SetParent(transform, worldPositionStays: false);
		_label = gameObject.AddComponent<TextMeshPro>();
		_label.font = Font();
		_label.fontSize = 2.4f;
		_label.alignment = TextAlignmentOptions.Center;
		_label.color = Color.white;
		_label.outlineWidth = 0.25f;
		_label.outlineColor = new Color32(0, 0, 0, 200);
		_label.sortingOrder = 5000;
		_label.rectTransform.sizeDelta = new Vector2(8f, 1f);
	}

	private static TMP_FontAsset Font()
	{
		if (_font != null)
		{
			return _font;
		}
		_font = TMP_Settings.defaultFontAsset;
		if (_font == null)
		{
			TextMeshProUGUI textMeshProUGUI = Object.FindObjectOfType<TextMeshProUGUI>();
			if (textMeshProUGUI != null)
			{
				_font = textMeshProUGUI.font;
			}
		}
		if (_font == null)
		{
			_font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault();
		}
		return _font;
	}

	private void LateUpdate()
	{
		if (!(_label == null))
		{
			if (_shown != Text)
			{
				_shown = Text;
				_label.text = (IsLocal ? ("<b>" + Text + "</b>") : Text);
				_label.color = (IsLocal ? new Color(1f, 0.95f, 0.7f) : Color.white);
			}
			Camera main = Camera.main;
			_label.transform.position = transform.position + new Vector3(0f, 2.4f, -0.5f);
			if (main != null)
			{
				_label.transform.rotation = main.transform.rotation;
			}
		}
	}

	private void OnDestroy()
	{
		if (_label != null)
		{
			Object.Destroy(_label.gameObject);
		}
	}
}
