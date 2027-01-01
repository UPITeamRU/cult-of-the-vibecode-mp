using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.Sync;

internal sealed class FaintMarker : MonoBehaviour
{
	private const float Strength = 0.35f;

	private SpriteRenderer[] _sprites;

	private Graphic[] _graphics;

	private float[] _spriteFull;

	private float[] _spriteWritten;

	private float[] _graphicFull;

	private float[] _graphicWritten;

	private void Awake()
	{
		_sprites = GetComponentsInChildren<SpriteRenderer>(includeInactive: true);
		_spriteFull = new float[_sprites.Length];
		_spriteWritten = new float[_sprites.Length];
		for (int i = 0; i < _sprites.Length; i++)
		{
			_spriteFull[i] = _sprites[i].color.a;
			_spriteWritten[i] = float.NaN;
		}
		_graphics = GetComponentsInChildren<Graphic>(includeInactive: true);
		_graphicFull = new float[_graphics.Length];
		_graphicWritten = new float[_graphics.Length];
		for (int j = 0; j < _graphics.Length; j++)
		{
			_graphicFull[j] = _graphics[j].color.a;
			_graphicWritten[j] = float.NaN;
		}
	}

	private void LateUpdate()
	{
		for (int i = 0; i < _sprites.Length; i++)
		{
			SpriteRenderer spriteRenderer = _sprites[i];
			if (!(spriteRenderer == null))
			{
				Color color = spriteRenderer.color;
				if (color.a != _spriteWritten[i])
				{
					_spriteFull[i] = color.a;
				}
				color.a = (_spriteWritten[i] = _spriteFull[i] * 0.35f);
				spriteRenderer.color = color;
			}
		}
		for (int j = 0; j < _graphics.Length; j++)
		{
			Graphic graphic = _graphics[j];
			if (!(graphic == null))
			{
				Color color2 = graphic.color;
				if (color2.a != _graphicWritten[j])
				{
					_graphicFull[j] = color2.a;
				}
				color2.a = (_graphicWritten[j] = _graphicFull[j] * 0.35f);
				graphic.color = color2;
			}
		}
	}

	private void OnDestroy()
	{
		for (int i = 0; i < _sprites.Length; i++)
		{
			SpriteRenderer spriteRenderer = _sprites[i];
			if (!(spriteRenderer == null))
			{
				Color color = spriteRenderer.color;
				color.a = _spriteFull[i];
				spriteRenderer.color = color;
			}
		}
		for (int j = 0; j < _graphics.Length; j++)
		{
			Graphic graphic = _graphics[j];
			if (!(graphic == null))
			{
				Color color2 = graphic.color;
				color2.a = _graphicFull[j];
				graphic.color = color2;
			}
		}
	}
}
