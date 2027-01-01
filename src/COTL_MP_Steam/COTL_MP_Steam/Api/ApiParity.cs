using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using COTL_API;
using COTL_API.Guid;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using HarmonyLib;

namespace COTL_MP_Steam.Api;

internal static class ApiParity
{
	internal sealed class MissingGroup
	{
		public string Guid = "";

		public string Name = "";

		public List<string> Keys = new List<string>();

		public int Count => Keys.Count;
	}

	private const string MaxKey = "maximumStoredValueForEnum";

	private const string TweakerGuid = "InfernoDragon0.cotl.CustomSpineLoader";

	private static readonly Dictionary<string, Dictionary<int, int>> HostToGuest = new Dictionary<string, Dictionary<int, int>>();

	public const int CustomIdStart = 5000;

	public static IReadOnlyDictionary<string, Dictionary<int, int>> Maps => HostToGuest;

	public static bool HasMaps => HostToGuest.Count > 0;

	public static int ToWire(string typeName, int id)
	{
		if (!MpSession.IsClient || id < 5000)
		{
			return id;
		}
		if (HostToGuest.TryGetValue(typeName, out var value))
		{
			foreach (KeyValuePair<int, int> item in value)
			{
				if (item.Value == id)
				{
					return item.Key;
				}
			}
		}
		return id;
	}

	public static int FromWire(string typeName, int id)
	{
		if (!MpSession.IsClient || id < 5000)
		{
			return id;
		}
		if (!HostToGuest.TryGetValue(typeName, out var value) || !value.TryGetValue(id, out var value2))
		{
			return id;
		}
		return value2;
	}

	public static void Register()
	{
		MpSession.Register(MsgId.ApiTable, OnTable);
		MpSession.OnStopped += HostToGuest.Clear;
	}

	public static Dictionary<string, int> LocalTable()
	{
		Dictionary<string, int> dictionary = new Dictionary<string, int>();
		if (!(AccessTools.Property(typeof(COTL_API.Plugin), "EnumData")?.GetValue(null) is Dictionary<string, object> dictionary2))
		{
			return dictionary;
		}
		foreach (KeyValuePair<string, object> item in dictionary2)
		{
			if (!(item.Key == "maximumStoredValueForEnum"))
			{
				if (item.Value is string s && int.TryParse(s, out var result))
				{
					dictionary[item.Key] = result;
				}
				else if (item.Value is long num)
				{
					dictionary[item.Key] = (int)num;
				}
				else if (item.Value is int value)
				{
					dictionary[item.Key] = value;
				}
				else if (item.Value is double num2)
				{
					dictionary[item.Key] = (int)num2;
				}
			}
		}
		return dictionary;
	}

	public static Dictionary<string, int> LiveTable()
	{
		Dictionary<string, int> dictionary = LocalTable();
		Dictionary<int, Type> requested = AccessTools.Field(typeof(GuidManager), "ReverseMapper")?.GetValue(null) as Dictionary<int, Type>;
		if (requested == null)
		{
			MpLog.Warn("COTL_API's ReverseMapper is not reachable; treating every stored id as live");
			return dictionary;
		}
		return dictionary.Where((KeyValuePair<string, int> pair) => requested.ContainsKey(pair.Value)).ToDictionary((KeyValuePair<string, int> pair) => pair.Key, (KeyValuePair<string, int> pair) => pair.Value);
	}

	public static void WriteKeys(NetWriter writer)
	{
		List<string> list = LiveTable().Keys.ToList();
		writer.WriteUShort((ushort)list.Count);
		foreach (string item in list)
		{
			writer.WriteString(item);
		}
	}

	public static List<string> ReadKeys(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		List<string> list = new List<string>(num);
		for (int i = 0; i < num; i++)
		{
			list.Add(reader.ReadString());
		}
		return list;
	}

	public static List<string> MissingOnGuest(List<string> guestKeys)
	{
		HashSet<string> have = new HashSet<string>(guestKeys);
		List<string> source = LiveTable().Keys.Where((string key) => !have.Contains(key)).ToList();
		List<string> list = source.Where(OwnedByTweaker).ToList();
		if (list.Count > 0)
		{
			MpLog.Info($"{list.Count} CultTweaker content ids are absent on the guest; content sync decides those");
		}
		return (from k in source
			where !OwnedByTweaker(k)
			orderby k
			select k).ToList();
	}

	private static bool OwnedByTweaker(string key)
	{
		return key.Contains("_InfernoDragon0.cotl.CustomSpineLoader_");
	}

	public static void SendTable()
	{
		Dictionary<string, int> table = LocalTable();
		MpSession.Send(MsgId.ApiTable, (NetWriter w) =>
		{
			w.WriteUShort((ushort)table.Count);
			foreach (KeyValuePair<string, int> item in table)
			{
				w.WriteString(item.Key);
				w.WriteInt(item.Value);
			}
		}, reliable: true);
		MpLog.Info($"sent {table.Count} COTL_API id entries");
	}

	private static void OnTable(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		Dictionary<string, int> dictionary = LocalTable();
		HostToGuest.Clear();
		int num2 = 0;
		for (int i = 0; i < num; i++)
		{
			string text = reader.ReadString();
			int num3 = reader.ReadInt();
			if (dictionary.TryGetValue(text, out var value))
			{
				string key = text.Substring(0, text.IndexOf('_'));
				if (!HostToGuest.TryGetValue(key, out var value2))
				{
					value2 = (HostToGuest[key] = new Dictionary<int, int>());
				}
				value2[num3] = value;
				if (num3 != value)
				{
					num2++;
				}
			}
		}
		MpLog.Info($"COTL_API id table received: {num} entries, {num2} differ from ours");
	}

	public static string DescribeMissing(List<string> missing)
	{
		List<string> guids = Chainloader.PluginInfos.Keys.OrderByDescending((string g) => g.Length).ToList();
		List<string> list = missing.Select((string key) =>
		{
			foreach (string item in guids)
			{
				string text2 = "_" + item + "_";
				int num = key.IndexOf(text2, StringComparison.Ordinal);
				if (num >= 0)
				{
					return key.Substring(num + text2.Length) + " (" + item + ")";
				}
			}
			return key;
		}).Distinct().Take(6)
			.ToList();
		string text = string.Join(", ", list);
		if (missing.Count > list.Count)
		{
			text += $" and {missing.Count - list.Count} more";
		}
		return text;
	}

	public static List<MissingGroup> GroupMissing(List<string> missing)
	{
		Dictionary<string, string> names = Chainloader.PluginInfos.ToDictionary((KeyValuePair<string, PluginInfo> pair) => pair.Key, (KeyValuePair<string, PluginInfo> pair) => pair.Value.Metadata.Name);
		return GroupMissing(missing, Chainloader.PluginInfos.Keys, names);
	}

	public static List<MissingGroup> GroupMissing(List<string> missing, IEnumerable<ModParity.ModEntry> plugins)
	{
		Dictionary<string, string> dictionary = new Dictionary<string, string>();
		foreach (ModParity.ModEntry plugin in plugins)
		{
			if (!string.IsNullOrEmpty(plugin.Guid))
			{
				dictionary[plugin.Guid] = plugin.Name;
			}
		}
		return GroupMissing(missing, dictionary.Keys, dictionary);
	}

	private static List<MissingGroup> GroupMissing(List<string> missing, IEnumerable<string> candidates, Dictionary<string, string> names)
	{
		List<string> list = candidates.OrderByDescending((string g) => g.Length).ToList();
		List<MissingGroup> list2 = new List<MissingGroup>();
		Dictionary<string, MissingGroup> dictionary = new Dictionary<string, MissingGroup>();
		foreach (string item in missing)
		{
			string text = "";
			foreach (string item2 in list)
			{
				if (item.IndexOf("_" + item2 + "_", StringComparison.Ordinal) >= 0)
				{
					text = item2;
					break;
				}
			}
			if (!dictionary.TryGetValue(text, out var value))
			{
				value = (dictionary[text] = new MissingGroup
				{
					Guid = text,
					Name = ((text.Length > 0 && names.TryGetValue(text, out var value2)) ? value2 : text)
				});
				list2.Add(value);
			}
			value.Keys.Add(item);
		}
		return (from g in list2
			orderby (g.Guid.Length == 0) ? 1 : 0, g.Count descending
			select g).ToList();
	}
}
