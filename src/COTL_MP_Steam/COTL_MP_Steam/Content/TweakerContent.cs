using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Bootstrap;
using CustomSpineLoader.Api;
using CustomSpineLoader.MapEditor;
using CustomSpineLoader.SpineLoaderHelper;

namespace COTL_MP_Steam.Content;

internal static class TweakerContent
{
	public const string TweakerGuid = "InfernoDragon0.cotl.CustomSpineLoader";

	private const string BridgeFolder = "CultTweaker";

	private const int BridgeDepth = 3;

	private const string ApiTypeName = "CustomSpineLoader.Api.CultTweakerApi";

	private const int LookContract = 4;

	private static int _contract = -1;

	public static bool Available => Chainloader.PluginInfos.ContainsKey("InfernoDragon0.cotl.CustomSpineLoader");

	public static bool SupportsLooks
	{
		get
		{
			if (Available)
			{
				return ApiContract() >= 4;
			}
			return false;
		}
	}

	public static string Root
	{
		get
		{
			if (!Chainloader.PluginInfos.TryGetValue("InfernoDragon0.cotl.CustomSpineLoader", out var value) || value.Location == null)
			{
				return null;
			}
			return Path.GetDirectoryName(value.Location);
		}
	}

	public static int ApiContract()
	{
		if (_contract >= 0)
		{
			return _contract;
		}
		int num = ReadContract();
		if (num >= 0)
		{
			_contract = num;
		}
		return num;
	}

	private static int ReadContract()
	{
		if (!Chainloader.PluginInfos.TryGetValue("InfernoDragon0.cotl.CustomSpineLoader", out var value) || value.Instance == null)
		{
			return -1;
		}
		try
		{
			return ((value.Instance.GetType().Assembly.GetType("CustomSpineLoader.Api.CultTweakerApi")?.GetField("ContractVersion", BindingFlags.Static | BindingFlags.Public))?.GetRawConstantValue() is int num) ? num : (-1);
		}
		catch (Exception ex)
		{
			MpLog.Warn("reading CultTweaker's contract version: " + ex.Message);
			return -1;
		}
	}

	public static List<ContentRoot> Roots()
	{
		List<ContentRoot> list = new List<ContentRoot>();
		string root = Root;
		if (root == null)
		{
			return list;
		}
		list.Add(new ContentRoot
		{
			Path = root,
			Owner = ""
		});
		string text = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
		foreach (string item in FindBridges(Paths.PluginPath, 0))
		{
			string text2 = Path.GetFullPath(item).TrimEnd(Path.DirectorySeparatorChar);
			if (!string.Equals(text2, text, StringComparison.OrdinalIgnoreCase) && !text2.StartsWith(text + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
			{
				list.Add(new ContentRoot
				{
					Path = item,
					Owner = OwnerOf(item)
				});
			}
		}
		return list;
	}

	private static IEnumerable<string> FindBridges(string directory, int depth)
	{
		if (depth > 3 || !Directory.Exists(directory))
		{
			yield break;
		}
		string[] directories;
		try
		{
			directories = Directory.GetDirectories(directory);
		}
		catch
		{
			yield break;
		}
		string[] array = directories;
		foreach (string text in array)
		{
			if (string.Equals(Path.GetFileName(text), "CultTweaker", StringComparison.OrdinalIgnoreCase))
			{
				yield return text;
				continue;
			}
			foreach (string item in FindBridges(text, depth + 1))
			{
				yield return item;
			}
		}
	}

	private static string OwnerOf(string bridge)
	{
		string fullPath = Path.GetFullPath(bridge);
		foreach (PluginInfo value in Chainloader.PluginInfos.Values)
		{
			if (value.Location != null)
			{
				string fullPath2 = Path.GetFullPath(Path.GetDirectoryName(value.Location) ?? "");
				if (fullPath.StartsWith(fullPath2 + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
				{
					return value.Metadata.Name;
				}
			}
		}
		return fullPath.Substring(Path.GetFullPath(Paths.PluginPath).Length).TrimStart(Path.DirectorySeparatorChar).Split(Path.DirectorySeparatorChar)
			.FirstOrDefault() ?? "another mod";
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static string HostSkinFolder()
	{
		string text = PlayerSpineLoader.ActiveSpineKey(0);
		if (string.IsNullOrEmpty(text))
		{
			return null;
		}
		string text2 = PlayerSpineLoader.SpineNameFromKey(text);
		if (!string.IsNullOrEmpty(text2))
		{
			return text2;
		}
		return null;
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static void ActivateDungeonMaps()
	{
		CTMapDungeon.RegisterAll();
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static bool ReloadFollowerSkin(string skinName)
	{
		return FollowerSpineLoader.Reload(skinName);
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static void ReloadFollowerWardrobe()
	{
		CultTweakerApi.ReloadFollowerWardrobe();
	}
}
