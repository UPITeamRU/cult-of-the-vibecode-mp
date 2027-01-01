using System;
using System.Collections.Generic;
using System.Reflection;
using Steamworks;
using UnityEngine;

namespace COTL_MP_Steam.UI;

internal sealed class PreReleaseBanner : MonoBehaviour
{
	private enum Corner
	{
		TopLeft,
		TopRight,
		BottomRight,
		BottomLeft
	}

	private const float Margin = 2f;

	private const float RescanSeconds = 2f;

	private const uint ExpectedAppId = 1313140u;

	private const float PadY = 2f;

	private float _nextScan;

	private readonly List<MonoBehaviour> _others = new List<MonoBehaviour>();

	private readonly Dictionary<Type, FieldInfo> _cornerFields = new Dictionary<Type, FieldInfo>();

	private readonly Dictionary<Type, FieldInfo> _hiddenFields = new Dictionary<Type, FieldInfo>();

	public static string Title { get; private set; }

	public static string User { get; private set; }

	public static uint AppId { get; private set; }

	public static bool WrongApp { get; private set; }

	public static float BottomLeftInsetPixels { get; private set; }

	public static string Tag
	{
		get
		{
			if (Title != null)
			{
				return Lang.Get("MP/Badge/Identity", Title, User, AppId);
			}
			return null;
		}
	}

	private static bool SteamReady
	{
		get
		{
			if (SteamManager.s_instance != null)
			{
				return SteamManager.s_instance.m_bInitialized;
			}
			return false;
		}
	}

	private static float ForeignBoxHeight => Mathf.Ceil((float)Mathf.Max(9, Screen.currentResolution.height / 110) * 1.15f) + 4f;

	private void Update()
	{
		if (Title == null && SteamReady)
		{
			string user;
			uint num;
			try
			{
				user = SteamFriends.GetPersonaName();
				num = SteamUtils.GetAppID().m_AppId;
			}
			catch (Exception ex)
			{
				MpLog.Info("banner: no Steam identity available (" + ex.Message + ")");
				user = "unknown";
				num = 0u;
			}
			WrongApp = num != 1313140;
			Title = $"{Plugin.PluginName} {Plugin.PluginVer} (protocol {Net.Protocol.Version})";
			User = user;
			AppId = num;
			MpLog.Info($"relay salt {(uint)((int)num * -1640531535) % 1000u}");
		}
		if (Time.unscaledTime >= _nextScan)
		{
			_nextScan = Time.unscaledTime + 2f;
			ScanOthers();
		}
		float num2 = 0f;
		foreach (MonoBehaviour other in _others)
		{
			if (other != null && CornerOf(other) == Corner.BottomLeft)
			{
				num2 += ForeignBoxHeight + 2f;
			}
		}
		BottomLeftInsetPixels = num2;
	}

	private void ScanOthers()
	{
		_others.Clear();
		MonoBehaviour[] array = UnityEngine.Object.FindObjectsOfType<MonoBehaviour>();
		foreach (MonoBehaviour monoBehaviour in array)
		{
			if (monoBehaviour == null || monoBehaviour == this || !monoBehaviour.isActiveAndEnabled)
			{
				continue;
			}
			Type type = monoBehaviour.GetType();
			if (!(type == typeof(PreReleaseBanner)) && type.Name.EndsWith("PreReleaseBanner"))
			{
				if (!_cornerFields.ContainsKey(type))
				{
					_cornerFields[type] = type.GetField("_corner", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				}
				if (!IsHidden(type))
				{
					_others.Add(monoBehaviour);
				}
			}
		}
	}

	private bool IsHidden(Type type)
	{
		if (!_hiddenFields.TryGetValue(type, out var value))
		{
			value = type.GetField("Hidden", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			if (value != null && value.FieldType != typeof(bool))
			{
				value = null;
			}
			_hiddenFields[type] = value;
		}
		if (value == null)
		{
			return false;
		}
		try
		{
			return (bool)value.GetValue(null);
		}
		catch
		{
			return false;
		}
	}

	private Corner? CornerOf(MonoBehaviour other)
	{
		FieldInfo fieldInfo = _cornerFields[other.GetType()];
		if (fieldInfo == null)
		{
			return null;
		}
		try
		{
			return (Corner)Convert.ToInt32(fieldInfo.GetValue(other));
		}
		catch
		{
			return null;
		}
	}
}
