using System;
using Steamworks;

namespace COTL_MP_Steam.Session;

internal static class DiscordLaunchHandler
{
	private readonly struct KeyHandle(object key) : IDisposable
	{
		public readonly object Key = key;

		public void Dispose()
		{
			(Key as IDisposable)?.Dispose();
		}
	}

	public static void Register(string applicationId)
	{
		try
		{
			uint appId = SteamUtils.GetAppID().m_AppId;
			string text = ReadSteamExe();
			string text2 = ((text != null) ? $"\"{text}\" steam://rungameid/{appId}" : $"explorer.exe \"steam://rungameid/{appId}\"");
			KeyHandle keyHandle = OpenOrCreate(CurrentUser(), "Software\\Classes\\discord-" + applicationId);
			try
			{
				KeyHandle keyHandle2 = OpenOrCreate(keyHandle.Key, "shell\\open\\command");
				try
				{
					if (object.Equals(GetValue(keyHandle2.Key, ""), text2))
					{
						MpLog.Info("Discord launch handler already registered");
						return;
					}
					SetValue(keyHandle.Key, "", "URL:Run game " + applicationId + " protocol");
					SetValue(keyHandle.Key, "URL Protocol", "");
					if (text != null)
					{
						KeyHandle keyHandle3 = OpenOrCreate(keyHandle.Key, "DefaultIcon");
						try
						{
							SetValue(keyHandle3.Key, "", text);
						}
						finally
						{
							((IDisposable)keyHandle3/*cast due to constrained. prefix*/).Dispose();
						}
					}
					SetValue(keyHandle2.Key, "", text2);
					MpLog.Info("Discord launch handler registered: " + text2);
				}
				finally
				{
					((IDisposable)keyHandle2/*cast due to constrained. prefix*/).Dispose();
				}
			}
			finally
			{
				((IDisposable)keyHandle/*cast due to constrained. prefix*/).Dispose();
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("could not register the Discord launch handler: " + ex.Message);
		}
	}

	private static string ReadSteamExe()
	{
		try
		{
			KeyHandle keyHandle = Open(CurrentUser(), "Software\\Valve\\Steam");
			try
			{
				string text = ((keyHandle.Key == null) ? null : (GetValue(keyHandle.Key, "SteamExe") as string));
				if (string.IsNullOrEmpty(text))
				{
					return null;
				}
				return text.Replace('/', '\\');
			}
			finally
			{
				((IDisposable)keyHandle/*cast due to constrained. prefix*/).Dispose();
			}
		}
		catch (Exception)
		{
			return null;
		}
	}

	private static object CurrentUser()
	{
		Type type = Type.GetType("Microsoft.Win32.Registry, mscorlib") ?? throw new InvalidOperationException("registry access is not available");
		return type.GetField("CurrentUser")?.GetValue(null) ?? type.GetProperty("CurrentUser")?.GetValue(null) ?? throw new InvalidOperationException("Registry.CurrentUser is not available");
	}

	private static KeyHandle OpenOrCreate(object parent, string path)
	{
		return new KeyHandle(parent.GetType().GetMethod("CreateSubKey", new Type[1] { typeof(string) }).Invoke(parent, new object[1] { path }));
	}

	private static KeyHandle Open(object parent, string path)
	{
		return new KeyHandle(parent.GetType().GetMethod("OpenSubKey", new Type[1] { typeof(string) }).Invoke(parent, new object[1] { path }));
	}

	private static object GetValue(object key, string name)
	{
		return key.GetType().GetMethod("GetValue", new Type[1] { typeof(string) }).Invoke(key, new object[1] { name });
	}

	private static void SetValue(object key, string name, string value)
	{
		key.GetType().GetMethod("SetValue", new Type[2]
		{
			typeof(string),
			typeof(object)
		}).Invoke(key, new object[2] { name, value });
	}
}
