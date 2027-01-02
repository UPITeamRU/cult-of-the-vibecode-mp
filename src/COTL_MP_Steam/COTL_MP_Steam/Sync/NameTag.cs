using System.Linq;
using TMPro;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal sealed class NameTag : MonoBehaviour
{
	private static TMP_FontAsset _font;

	private TextMeshPro _label;

	private string _shown;

	private string _name;
	private int _slot = -1;
	private bool _local;
	private Spine.Skeleton _tinted;
	private Color _original;
	private Color _applied;

	internal bool MatchesSlot(int slot) => _slot == slot && _label != null &&
		_label.enabled && _label.text.StartsWith($"P{slot + 1} · ", System.StringComparison.Ordinal) &&
		(slot < 2 || (_tinted != null && _tinted.R == _applied.r &&
			_tinted.G == _applied.g && _tinted.B == _applied.b));

	internal void SetIdentity(PlayerFarming player, int slot, string name)
	{
		name = name.Replace('\n', ' ').Replace('\r', ' ');
		if (_slot != slot || _name != name || _local != (player == Slots.Local))
		{
			RestoreTint();
			_slot = slot;
			_name = name;
			_local = player == Slots.Local;
			_shown = null;
		}
		// Slot 3 wears turquoise on every machine, including its owner's local goat.
		var skeleton = player.Spine != null ? player.Spine.Skeleton : null;
		if (_tinted != skeleton || (_tinted != null && _tinted.R == 1f && _tinted.G == 1f && _tinted.B == 1f))
			RestoreTint();
		if (slot < 2 || skeleton == null || _tinted != null) return;
		_tinted = skeleton;
		_original = new Color(skeleton.R, skeleton.G, skeleton.B);
		_applied = _original * (slot == 2 ? new Color(0.35f, 1f, 0.89f) : new Color(1f, 0.6f, 0.36f));
		skeleton.R = _applied.r;
		skeleton.G = _applied.g;
		skeleton.B = _applied.b;
	}

	private void RestoreTint()
	{
		if (_tinted == null) return;
		if (_tinted.R == _applied.r && _tinted.G == _applied.g && _tinted.B == _applied.b)
		{
			_tinted.R = _original.r;
			_tinted.G = _original.g;
			_tinted.B = _original.b;
		}
		_tinted = null;
	}

	private void Start()
	{
		GameObject gameObject = new GameObject("MP NameTag");
		gameObject.transform.SetParent(transform, worldPositionStays: false);
		_label = gameObject.AddComponent<TextMeshPro>();
		_label.font = Font();
		_label.fontSize = 2.4f;
		_label.richText = false;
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
			string status = _local ? PartyArrival.Status : "";
			if (_shown != status)
			{
				_shown = status;
				_label.text = $"P{_slot + 1} · {_name}{status}";
				_label.fontStyle = _local ? FontStyles.Bold : FontStyles.Normal;
				_label.color = _slot switch {
					0 => new Color(1f, 0.88f, 0.48f),
					1 => new Color(0.85f, 0.72f, 1f),
					2 => new Color(0.35f, 1f, 0.89f),
					_ => new Color(1f, 0.6f, 0.36f)
				};
			}
			Camera main = Camera.main;
			_label.transform.position = transform.position + new Vector3(0f, 2.4f + Mathf.Max(0, _slot - 1) * 0.45f, -0.5f);
			if (main != null)
			{
				_label.transform.rotation = main.transform.rotation;
			}
		}
	}

	private void OnDestroy()
	{
		RestoreTint();
		if (_label != null)
		{
			Object.Destroy(_label.gameObject);
		}
	}
}
