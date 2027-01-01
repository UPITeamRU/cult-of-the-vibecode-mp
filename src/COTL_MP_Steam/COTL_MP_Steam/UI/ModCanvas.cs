using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal static class ModCanvas
{
	public const int SortingOrder = 5100;

	public static readonly Vector2 ReferenceResolution = new Vector2(1920f, 1080f);

	private static Canvas _canvas;

	private static readonly List<GraphicRaycaster> Raycasters = new List<GraphicRaycaster>();

	private static readonly List<RaycastResult> Hits = new List<RaycastResult>();

	private static PointerEventData _pointer;

	private static EventSystem _pointerSystem;

	private static int _checkedFrame = -1;

	private static bool _captured;

	public static Canvas Canvas
	{
		get
		{
			Ensure();
			return _canvas;
		}
	}

	public static RectTransform Root => (RectTransform)Canvas.transform;

	public static float ScaleFactor => Canvas.scaleFactor;

	public static bool PointerCaptured
	{
		get
		{
			if (_checkedFrame == Time.frameCount)
			{
				return _captured;
			}
			_checkedFrame = Time.frameCount;
			_captured = MouseButtonActive() && PointerOverInteractive();
			return _captured;
		}
	}

	private static void Ensure()
	{
		if (!(_canvas != null))
		{
			GameObject gameObject = new GameObject("COTL MP Steam UI", typeof(RectTransform))
			{
				layer = 5
			};
			Object.DontDestroyOnLoad(gameObject);
			_canvas = gameObject.AddComponent<Canvas>();
			_canvas.renderMode = RenderMode.ScreenSpaceOverlay;
			_canvas.sortingOrder = 5100;
			CanvasScaler canvasScaler = gameObject.AddComponent<CanvasScaler>();
			canvasScaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
			canvasScaler.referenceResolution = ReferenceResolution;
			canvasScaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
			canvasScaler.matchWidthOrHeight = 0.5f;
			canvasScaler.referencePixelsPerUnit = 100f;
			gameObject.AddComponent<GraphicRaycaster>();
		}
	}

	public static RectTransform CreateLayer(string name, int sortingOffset, bool interactive = false)
	{
		RectTransform rectTransform = Ui.Node(Root, name);
		Ui.Stretch(rectTransform);
		Canvas canvas = rectTransform.gameObject.AddComponent<Canvas>();
		canvas.overrideSorting = true;
		canvas.sortingOrder = 5100 + sortingOffset;
		if (interactive)
		{
			Raycasters.Add(rectTransform.gameObject.AddComponent<GraphicRaycaster>());
			EnsureEventSystem();
		}
		return rectTransform;
	}

	private static bool MouseButtonActive()
	{
		for (int i = 0; i < 3; i++)
		{
			if (Input.GetMouseButton(i) || Input.GetMouseButtonDown(i) || Input.GetMouseButtonUp(i))
			{
				return true;
			}
		}
		return false;
	}

	private static bool PointerOverInteractive()
	{
		EventSystem current = EventSystem.current;
		if (current == null)
		{
			return false;
		}
		if (_pointer == null || _pointerSystem != current)
		{
			_pointer = new PointerEventData(current);
			_pointerSystem = current;
		}
		_pointer.position = Input.mousePosition;
		Raycasters.RemoveAll((GraphicRaycaster raycaster) => raycaster == null);
		foreach (GraphicRaycaster raycaster in Raycasters)
		{
			if (raycaster.isActiveAndEnabled)
			{
				Hits.Clear();
				raycaster.Raycast(_pointer, Hits);
				if (Hits.Count > 0)
				{
					return true;
				}
			}
		}
		return false;
	}

	public static RectTransform CreatePixelCanvas(string name, int sortingOrder)
	{
		GameObject gameObject = new GameObject(name, typeof(RectTransform))
		{
			layer = 5
		};
		Object.DontDestroyOnLoad(gameObject);
		Canvas canvas = gameObject.AddComponent<Canvas>();
		canvas.renderMode = RenderMode.ScreenSpaceOverlay;
		canvas.sortingOrder = sortingOrder;
		CanvasScaler canvasScaler = gameObject.AddComponent<CanvasScaler>();
		canvasScaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
		canvasScaler.scaleFactor = 1f;
		canvasScaler.referencePixelsPerUnit = 100f;
		return (RectTransform)gameObject.transform;
	}

	public static void EnsureEventSystem()
	{
		if (!(EventSystem.current != null) && !(Object.FindObjectOfType<EventSystem>() != null))
		{
			GameObject gameObject = new GameObject("COTL MP Steam EventSystem");
			gameObject.AddComponent<EventSystem>();
			gameObject.AddComponent<StandaloneInputModule>();
		}
	}
}
