using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace COTL_MP_Steam.Content;

internal static class DownloadRecord
{
	private const string FileName = "downloaded-content.json";

	private static Dictionary<string, string> _hashes;

	private static string PathOnDisk => Path.Combine(Plugin.PluginPath, "downloaded-content.json");

	private static Dictionary<string, string> Load()
	{
		if (_hashes != null)
		{
			return _hashes;
		}
		_hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		try
		{
			if (File.Exists(PathOnDisk))
			{
				Dictionary<string, string> dictionary = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(PathOnDisk));
				if (dictionary != null)
				{
					foreach (KeyValuePair<string, string> item in dictionary)
					{
						_hashes[item.Key] = item.Value;
					}
				}
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("could not read the download record: " + ex.Message);
		}
		return _hashes;
	}

	public static bool Matches(string relativePath, string hostHash)
	{
		if (Load().TryGetValue(relativePath, out var value))
		{
			return value == hostHash;
		}
		return false;
	}

	public static void Remember(string relativePath, string hostHash)
	{
		if (!string.IsNullOrEmpty(hostHash))
		{
			Load()[relativePath] = hostHash;
		}
	}

	public static void Save()
	{
		if (_hashes == null)
		{
			return;
		}
		try
		{
			File.WriteAllText(PathOnDisk, JsonConvert.SerializeObject(_hashes, Formatting.Indented));
		}
		catch (Exception ex)
		{
			MpLog.Warn("could not write the download record: " + ex.Message);
		}
	}
}
