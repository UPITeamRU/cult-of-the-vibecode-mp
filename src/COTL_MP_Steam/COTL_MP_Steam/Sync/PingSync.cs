using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.UI;
using Lamb.UI;
using Steamworks;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class PingSync
{
	private sealed class Marker : MonoBehaviour
	{
		public SpriteRenderer Ring;

		public float Born;

		public float BaseScale;

		private void Update()
		{
			float num = Time.unscaledTime - Born;
			if (num >= 4f)
			{
				Object.Destroy(gameObject);
				return;
			}
			float num2 = 1f + 0.25f * Mathf.Sin(num * 6f);
			Ring.transform.localScale = Vector3.one * BaseScale * num2;
			Color color = Ring.color;
			color.a = ((num > 3f) ? (4f - num) : 1f);
			Ring.color = color;
		}
	}

	private const float CooldownSeconds = 0.5f;

	private const float LifeSeconds = 4f;

	private static readonly Color SelfColor = new Color(0.95f, 0.76f, 0.31f);

	private static readonly Color OtherColor = Color.white;

	private static float _nextAllowed;

	private static Sprite _ring;

	private static Font _font;

	public static void Register()
	{
		MpSession.Register(MsgId.WorldPing, OnPing);
	}

	public static void Update()
	{
		if (!MpSession.Active || ChatBox.Typing || !Slots.InPlayableScene || !Input.GetMouseButtonDown(2) || UIMenuBase.ActiveMenus.Count > 0 || Time.unscaledTime < _nextAllowed)
		{
			return;
		}
		Camera main = Camera.main;
		if (main == null)
		{
			MpLog.Warn("ping: no main camera in this scene");
			return;
		}
		_nextAllowed = Time.unscaledTime + 0.5f;
		Vector3 world = ScreenToWorld(main, Input.mousePosition);
		Show(world, SteamFriends.GetPersonaName(), self: true);
		Toasts.Show(Tone.Neutral, "!", Lang.Get("MP/Toast/YouPinged"));
		MpSession.Send(MsgId.WorldPing, (NetWriter w) =>
		{
			w.WriteVector3(world);
		}, reliable: true);
	}

	private static Vector3 ScreenToWorld(Camera camera, Vector3 screen)
	{
		Ray ray = camera.ScreenPointToRay(screen);
		if (Mathf.Abs(ray.direction.z) < 1E-06f)
		{
			return new Vector3(ray.origin.x, ray.origin.y, 0f);
		}
		float num = (0f - ray.origin.z) / ray.direction.z;
		Vector3 result = ray.origin + ray.direction * num;
		result.z = 0f;
		return result;
	}

	private static void OnPing(NetReader reader)
	{
		Show(reader.ReadVector3(), MpSession.PeerName, self: false);
		Toasts.Show(Tone.Neutral, "!", Lang.Get("MP/Toast/PeerPinged", MpSession.PeerName));
	}

	private static void Show(Vector3 world, string name, bool self)
	{
		Color color = (self ? SelfColor : OtherColor);
		Bleat(world, self ? Slots.Local : Slots.Remote);
		GameObject gameObject = new GameObject("MP Ping");
		gameObject.transform.position = world;
		GameObject gameObject2 = new GameObject("Ring");
		gameObject2.transform.SetParent(gameObject.transform, worldPositionStays: false);
		SpriteRenderer spriteRenderer = gameObject2.AddComponent<SpriteRenderer>();
		spriteRenderer.sprite = RingSprite();
		spriteRenderer.color = color;
		spriteRenderer.sortingOrder = 5000;
		Marker marker = gameObject.AddComponent<Marker>();
		marker.Ring = spriteRenderer;
		marker.Born = Time.unscaledTime;
		marker.BaseScale = 1.4f;
		Font font = LabelFont();
		if (font != null)
		{
			GameObject gameObject3 = new GameObject("Name");
			gameObject3.transform.SetParent(gameObject.transform, worldPositionStays: false);
			gameObject3.transform.localPosition = new Vector3(0f, 1.1f, 0f);
			TextMesh textMesh = gameObject3.AddComponent<TextMesh>();
			textMesh.font = font;
			textMesh.text = name;
			textMesh.fontSize = 48;
			textMesh.characterSize = 0.08f;
			textMesh.anchor = TextAnchor.LowerCenter;
			textMesh.alignment = TextAlignment.Center;
			textMesh.color = color;
			MeshRenderer component = gameObject3.GetComponent<MeshRenderer>();
			component.sharedMaterial = font.material;
			component.sortingOrder = 5001;
		}
	}

	private static void Bleat(Vector3 world, PlayerFarming player)
	{
		if (!(AudioManager.Instance == null))
		{
			string soundPath = ((player != null && !player.isLamb) ? "event:/player/goat_player/goat_bleat" : "event:/player/speak_to_follower_noBookPage");
			if (player != null)
			{
				AudioManager.Instance.PlayOneShot(soundPath, player.gameObject);
			}
			else
			{
				AudioManager.Instance.PlayOneShot(soundPath, world);
			}
		}
	}

	private static Sprite RingSprite()
	{
		if (_ring != null)
		{
			return _ring;
		}
		Texture2D texture2D = new Texture2D(96, 96, TextureFormat.RGBA32, mipChain: false)
		{
			hideFlags = HideFlags.HideAndDontSave
		};
		Color32[] array = new Color32[9216];
		float num = 47.5f;
		for (int i = 0; i < 96; i++)
		{
			for (int j = 0; j < 96; j++)
			{
				float num2 = Mathf.Sqrt(((float)j - num) * ((float)j - num) + ((float)i - num) * ((float)i - num)) / num;
				float num3;
				if (num2 > 1f)
				{
					num3 = 0f;
				}
				else if (num2 > 0.82f)
				{
					num3 = 1f;
				}
				else
				{
					num3 = ((!(num2 < 0.12f)) ? 0.12f : 1f);
				}
				array[i * 96 + j] = new Color32(byte.MaxValue, byte.MaxValue, byte.MaxValue, (byte)(num3 * 255f));
			}
		}
		texture2D.SetPixels32(array);
		texture2D.Apply();
		_ring = Sprite.Create(texture2D, new Rect(0f, 0f, 96f, 96f), new Vector2(0.5f, 0.5f), 64f);
		_ring.hideFlags = HideFlags.HideAndDontSave;
		return _ring;
	}

	private static Font LabelFont()
	{
		if (_font != null)
		{
			return _font;
		}
		_font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
		if (_font == null)
		{
			_font = Resources.GetBuiltinResource<Font>("Arial.ttf");
		}
		return _font;
	}
}
