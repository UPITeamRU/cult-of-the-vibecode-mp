using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace COTL_MP_Steam.UI;

internal static class Toasts
{
	private sealed class Toast
	{
		public RectTransform Rect;

		public CanvasGroup Group;

		public string Key;

		public float Born;

		public float Life;

		public float Height;

		public float Y;

		public float Dismissed = -1f;

		public bool Placed;

		public bool Ask;

		public ProgressBar Timer;

		public Action Yes;

		public Action No;
	}

	private sealed class AskRequest
	{
		public Tone Tone;

		public string Icon;

		public string Title;

		public string YesLabel;

		public string NoLabel;

		public float Seconds;

		public Action Yes;

		public Action No;
	}

	private const int LayerOffset = 60;

	private const float Top = 560f;

	private const float Right = 16f;

	private const float Width = 380f;

	private const float Gap = 8f;

	private const float PadX = 14f;

	private const float PadY = 10f;

	private const float IconSize = 28f;

	private const float IconGap = 12f;

	private const float TitleSize = 15f;

	private const float DetailSize = 13f;

	private const float ButtonHeight = 34f;

	private const float ButtonGap = 8f;

	private const float TimerHeight = 4f;

	private const float Seconds = 4f;

	private const float FadeIn = 0.18f;

	private const float FadeOut = 0.35f;

	private const float Slide = 36f;

	private const float Follow = 14f;

	private const int MaxShown = 3;

	private static readonly List<Toast> Stack = new List<Toast>();

	private static readonly Queue<AskRequest> Waiting = new Queue<AskRequest>();

	private static RectTransform _layer;

	private static Toast _ask;

	public static void Show(Tone tone, string icon, string title, string detail = null)
	{
		if (string.IsNullOrEmpty(title))
		{
			return;
		}
		MpLog.Info(string.IsNullOrEmpty(detail) ? ("[toast] " + title) : ("[toast] " + title + " - " + detail));
		float unscaledTime = Time.unscaledTime;
		string[] array = new string[7];
		int num = (int)tone;
		array[0] = num.ToString();
		array[1] = "|";
		array[2] = icon;
		array[3] = "|";
		array[4] = title;
		array[5] = "|";
		array[6] = detail;
		string text = string.Concat(array);
		foreach (Toast item in Stack)
		{
			if (!item.Ask && !(item.Dismissed >= 0f) && !(item.Key != text))
			{
				item.Born = unscaledTime;
				return;
			}
		}
		int num2 = 0;
		foreach (Toast item2 in Stack)
		{
			if (!item2.Ask && item2.Dismissed < 0f)
			{
				num2++;
			}
		}
		foreach (Toast item3 in Stack)
		{
			if (num2 < 3)
			{
				break;
			}
			if (!item3.Ask && !(item3.Dismissed >= 0f))
			{
				item3.Dismissed = unscaledTime;
				num2--;
			}
		}
		EnsureLayer();
		Toast toast = Build(tone, icon, title, detail, null);
		toast.Key = text;
		toast.Life = 4f;
		Stack.Add(toast);
	}

	public static void Ask(Tone tone, string icon, string title, string yesLabel, string noLabel, float seconds, Action yes, Action no)
	{
		MpLog.Info("[toast] asks: " + title);
		Waiting.Enqueue(new AskRequest
		{
			Tone = tone,
			Icon = icon,
			Title = title,
			YesLabel = yesLabel,
			NoLabel = noLabel,
			Seconds = seconds,
			Yes = yes,
			No = no
		});
	}

	public static void Update()
	{
		if (_layer == null && Waiting.Count == 0)
		{
			return;
		}
		float unscaledTime = Time.unscaledTime;
		if (_ask == null && Waiting.Count > 0)
		{
			EnsureLayer();
			AskRequest askRequest = Waiting.Dequeue();
			_ask = Build(askRequest.Tone, askRequest.Icon, askRequest.Title, null, askRequest);
			_ask.Life = askRequest.Seconds;
			Stack.Add(_ask);
		}
		for (int i = 0; i < Stack.Count; i++)
		{
			Toast toast = Stack[i];
			if (!(toast.Dismissed >= 0f) && !(unscaledTime - toast.Born < toast.Life))
			{
				if (toast.Ask)
				{
					Resolve(toast, accept: false);
				}
				else
				{
					toast.Dismissed = unscaledTime;
				}
			}
		}
		for (int num = Stack.Count - 1; num >= 0; num--)
		{
			Toast toast2 = Stack[num];
			if (!(toast2.Dismissed < 0f) && !(unscaledTime - toast2.Dismissed < 0.35f))
			{
				if (_ask == toast2)
				{
					_ask = null;
				}
				Ui.Destroy(toast2.Rect);
				Stack.RemoveAt(num);
			}
		}
		if (_layer == null)
		{
			return;
		}
		bool flag = Stack.Count > 0;
		if (_layer.gameObject.activeSelf != flag)
		{
			_layer.gameObject.SetActive(flag);
		}
		if (!flag)
		{
			return;
		}
		float unscaledDeltaTime = Time.unscaledDeltaTime;
		float y = 560f;
		foreach (Toast item in Stack)
		{
			if (item.Ask)
			{
				y = Arrange(item, y, unscaledTime, unscaledDeltaTime);
			}
		}
		for (int num2 = Stack.Count - 1; num2 >= 0; num2--)
		{
			if (!Stack[num2].Ask)
			{
				y = Arrange(Stack[num2], y, unscaledTime, unscaledDeltaTime);
			}
		}
	}

	private static float Arrange(Toast toast, float y, float now, float dt)
	{
		if (!toast.Placed)
		{
			toast.Placed = true;
			toast.Y = y;
		}
		else
		{
			toast.Y = Mathf.Lerp(toast.Y, y, 1f - Mathf.Exp(-14f * dt));
		}
		float num = Mathf.Clamp01((now - toast.Born) / 0.18f);
		float num2 = ((toast.Dismissed >= 0f) ? (1f - Mathf.Clamp01((now - toast.Dismissed) / 0.35f)) : 1f);
		toast.Group.alpha = num * num2;
		Ui.Place(toast.Rect, new Vector2(1f, 1f), new Vector2(-16f + (1f - num) * 36f, 0f - toast.Y), new Vector2(380f, toast.Height));
		if (toast.Timer != null && toast.Dismissed < 0f)
		{
			toast.Timer.Value = 1f - (now - toast.Born) / toast.Life;
		}
		return y + toast.Height + 8f;
	}

	private static void Resolve(Toast toast, bool accept)
	{
		if (toast.Dismissed >= 0f)
		{
			return;
		}
		toast.Dismissed = Time.unscaledTime;
		toast.Group.interactable = false;
		toast.Group.blocksRaycasts = false;
		if (_ask == toast)
		{
			_ask = null;
		}
		Action action = (accept ? toast.Yes : toast.No);
		try
		{
			action?.Invoke();
		}
		catch (Exception ex)
		{
			MpLog.Error("toast action failed: " + ex);
		}
	}

	private static void EnsureLayer()
	{
		if (_layer == null)
		{
			_layer = ModCanvas.CreateLayer("Toasts", 60, interactive: true);
		}
		if (!_layer.gameObject.activeSelf)
		{
			_layer.gameObject.SetActive(value: true);
		}
	}

	private static Color IconFill(Tone tone)
	{
		if (tone != Tone.Neutral)
		{
			return Palette.FillOf(tone);
		}
		return Palette.AccentSoft;
	}

	private static Color IconInk(Tone tone)
	{
		if (tone != Tone.Neutral)
		{
			return Palette.StatusOf(tone);
		}
		return Palette.Accent;
	}

	private static Toast Build(Tone tone, string icon, string title, string detail, AskRequest request)
	{
		bool flag = request != null;
		Plate plate = Plate.Create(_layer, "Toast", Palette.Plate, 12, flag, Elevation.Low);
		CanvasGroup canvasGroup = plate.Rect.gameObject.AddComponent<CanvasGroup>();
		canvasGroup.interactable = flag;
		canvasGroup.blocksRaycasts = flag;
		canvasGroup.alpha = 0f;
		Toast toast = new Toast
		{
			Rect = plate.Rect,
			Group = canvasGroup,
			Born = Time.unscaledTime,
			Ask = flag
		};
		if (flag)
		{
			toast.Yes = request.Yes;
			toast.No = request.No;
		}
		float num = 54f;
		float width = 380f - num - 14f;
		TextMeshProUGUI textMeshProUGUI = Ui.Text(plate.Rect, "Title", title, 15f, Palette.TextEmph, TextAlignmentOptions.TopLeft, wrap: true);
		float num2 = Mathf.Ceil(Ui.MeasureHeight(textMeshProUGUI, title, width));
		float num3 = num2;
		TextMeshProUGUI textMeshProUGUI2 = null;
		float num4 = 0f;
		if (!string.IsNullOrEmpty(detail))
		{
			textMeshProUGUI2 = Ui.Text(plate.Rect, "Detail", detail, 13f, Palette.Muted, TextAlignmentOptions.TopLeft, wrap: true);
			num4 = Mathf.Ceil(Ui.MeasureHeight(textMeshProUGUI2, detail, width));
			num3 += 2f + num4;
		}
		float num5 = Mathf.Max(num3, 28f);
		Plate plate2 = Plate.Create(plate.Rect, "Icon", IconFill(tone), 14);
		Ui.TopLeft(plate2.Rect, 14f, 10f + (num5 - 28f) * 0.5f, 28f, 28f);
		TextMeshProUGUI textMeshProUGUI3 = Ui.Text(plate2.Rect, "Mark", icon ?? "", 14f, IconInk(tone), TextAlignmentOptions.Center);
		textMeshProUGUI3.fontStyle = FontStyles.Bold;
		textMeshProUGUI3.overflowMode = TextOverflowModes.Overflow;
		Ui.Stretch(textMeshProUGUI3.rectTransform);
		float num6 = 10f + (num5 - num3) * 0.5f;
		Ui.TopLeft(textMeshProUGUI.rectTransform, num, num6, width, num2);
		if (textMeshProUGUI2 != null)
		{
			Ui.TopLeft(textMeshProUGUI2.rectTransform, num, num6 + num2 + 2f, width, num4);
		}
		float num7 = 20f + num5;
		if (flag)
		{
			float num8 = num7 - 10f + 10f;
			float num9 = num;
			ModButton modButton = ModButton.Create(plate.Rect, "Yes", request.YesLabel, ButtonStyle.Primary, () =>
			{
				Resolve(toast, accept: true);
			});
			Ui.TopLeft(modButton.Rect, num9, num8, modButton.Width, 34f);
			num9 += modButton.Width + 8f;
			ModButton modButton2 = ModButton.Create(plate.Rect, "No", request.NoLabel, ButtonStyle.Secondary, () =>
			{
				Resolve(toast, accept: false);
			});
			Ui.TopLeft(modButton2.Rect, num9, num8, modButton2.Width, 34f);
			num8 += 44f;
			toast.Timer = ProgressBar.Create(plate.Rect, "Timer", Palette.Accent);
			Ui.TopLeft(toast.Timer.Rect, 14f, num8, 352f, 4f);
			toast.Timer.Value = 1f;
			num7 = num8 + 4f + 10f;
		}
		toast.Height = num7;
		return toast;
	}
}
