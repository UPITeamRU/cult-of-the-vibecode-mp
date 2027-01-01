using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using COTL_API.CustomLocalization;
using I2.Loc;

namespace COTL_MP_Steam;

internal static class Lang
{
	private sealed class EnglishScope : IDisposable
	{
		private bool _disposed;

		public void Dispose()
		{
			if (!_disposed)
			{
				_disposed = true;
				_englishOnly--;
			}
		}
	}

	private const string Folder = "Assets/Localization";

	private const string BaseLanguage = "English";

	private static readonly Regex Entry = new Regex("^\\s*\"(?<key>[^\"]+)\"\\s*,\\s*\"(?<value>.*)\"\\s*$");

	private static readonly Dictionary<string, string> EnglishText = new Dictionary<string, string>();

	private static int _englishOnly;

	public static void Load(string pluginPath)
	{
		string text = Path.Combine(pluginPath, "Assets/Localization");
		if (!Directory.Exists(text))
		{
			MpLog.Warn("language files not found in " + text + "; UI text will show keys");
			return;
		}
		string[] files = Directory.GetFiles(text, "*.language");
		foreach (string text2 in files)
		{
			string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(text2);
			if (fileNameWithoutExtension == "English")
			{
				Parse(text2, EnglishText);
			}
			try
			{
				CustomLocalizationManager.LoadLocalization(fileNameWithoutExtension, text2);
				MpLog.Info("language loaded: " + fileNameWithoutExtension);
			}
			catch (Exception ex)
			{
				MpLog.Warn("language " + fileNameWithoutExtension + " could not be loaded: " + ex.Message);
			}
		}
	}

	public static string Get(string key)
	{
		string value = null;
		if (_englishOnly == 0)
		{
			try
			{
				value = LocalizationManager.GetTranslation(key);
			}
			catch
			{
				value = null;
			}
		}
		if (string.IsNullOrEmpty(value) || value == key)
		{
			EnglishText.TryGetValue(key, out value);
		}
		if (!string.IsNullOrEmpty(value))
		{
			return value;
		}
		return key;
	}

	public static string Get(string key, params object[] args)
	{
		string text = Get(key);
		try
		{
			return string.Format(CultureInfo.InvariantCulture, text, args);
		}
		catch (FormatException)
		{
			return text;
		}
	}

	public static string Count(string key, int count, params object[] extra)
	{
		object[] array = new object[extra.Length + 1];
		array[0] = count.ToString(CultureInfo.InvariantCulture);
		Array.Copy(extra, 0, array, 1, extra.Length);
		return Get(key + ((count == 1) ? "/One" : "/Many"), array);
	}

	public static IDisposable English()
	{
		_englishOnly++;
		return new EnglishScope();
	}

	private static void Parse(string file, Dictionary<string, string> into)
	{
		string[] array = File.ReadAllLines(file);
		foreach (string input in array)
		{
			Match match = Entry.Match(input);
			if (match.Success)
			{
				into[match.Groups["key"].Value] = match.Groups["value"].Value;
			}
		}
	}
}
