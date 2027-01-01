using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using BepInEx;
using BepInEx.Bootstrap;
using COTL_MP_Steam.Net;

namespace COTL_MP_Steam.Session;

internal static class ModParity
{
	internal struct ModEntry
	{
		public string Guid;

		public string Name;

		public string Version;

		public string Hash;

		public string Label => Name + " " + Version + " (" + Short(Hash) + ")";
	}

	internal enum ModStatus
	{
		MissingHere,
		MissingOnHost,
		Differs,
		Match
	}

	internal sealed class Row
	{
		public string Guid;

		public string Name;

		public ModEntry? Yours;

		public ModEntry? Host;

		public ModStatus Status;

		public bool IsProblem => Status != ModStatus.Match;

		public bool SameVersion
		{
			get
			{
				if (Yours.HasValue && Host.HasValue)
				{
					return Yours.Value.Version == Host.Value.Version;
				}
				return false;
			}
		}

		public string YoursText => Cell(Yours);

		public string HostText => Cell(Host);

		private static string Cell(ModEntry? entry)
		{
			if (!entry.HasValue)
			{
				return "";
			}
			return entry.Value.Version + " (" + Short(entry.Value.Hash) + ")";
		}
	}

	private static List<ModEntry> _local;

	public static List<ModEntry> Local()
	{
		if (_local != null)
		{
			return _local;
		}
		Dictionary<string, string> dictionary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		_local = new List<ModEntry>();
		foreach (PluginInfo value2 in Chainloader.PluginInfos.Values)
		{
			string text = value2.Location ?? "";
			if (!dictionary.TryGetValue(text, out var value))
			{
				value = (dictionary[text] = HashFile(text));
			}
			_local.Add(new ModEntry
			{
				Guid = value2.Metadata.GUID,
				Name = value2.Metadata.Name,
				Version = value2.Metadata.Version.ToString(),
				Hash = value
			});
		}
		// Core is a library, so Chainloader does not include it in PluginInfos.
		var core = typeof(Core.Sync.SnapshotSmoother).Assembly;
		_local.Add(new ModEntry
		{
			Guid = Plugin.PluginGuid + ".Core",
			Name = core.GetName().Name,
			Version = core.GetName().Version.ToString(),
			Hash = HashFile(core.Location)
		});
		_local.Sort((ModEntry a, ModEntry b) => string.CompareOrdinal(a.Guid, b.Guid));
		return _local;
	}

	private static string HashFile(string path)
	{
		try
		{
			using MD5 mD = MD5.Create();
			using FileStream inputStream = File.OpenRead(path);
			return BitConverter.ToString(mD.ComputeHash(inputStream)).Replace("-", "").ToLowerInvariant();
		}
		catch (Exception ex)
		{
			MpLog.Warn("could not hash " + path + ": " + ex.Message);
			return "";
		}
	}

	public static void Write(NetWriter writer)
	{
		List<ModEntry> list = Local();
		writer.WriteUShort((ushort)list.Count);
		foreach (ModEntry item in list)
		{
			writer.WriteString(item.Guid);
			writer.WriteString(item.Name);
			writer.WriteString(item.Version);
			writer.WriteString(item.Hash);
		}
	}

	public static List<ModEntry> Read(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		List<ModEntry> list = new List<ModEntry>(num);
		for (int i = 0; i < num; i++)
		{
			list.Add(new ModEntry
			{
				Guid = reader.ReadString(),
				Name = reader.ReadString(),
				Version = reader.ReadString(),
				Hash = reader.ReadString()
			});
		}
		return list;
	}

	public static List<Row> Diff(List<ModEntry> host, List<ModEntry> guest)
	{
		Dictionary<string, ModEntry> dictionary = host.ToDictionary((ModEntry m) => m.Guid);
		Dictionary<string, ModEntry> dictionary2 = guest.ToDictionary((ModEntry m) => m.Guid);
		List<Row> list = new List<Row>();
		List<Row> list2 = new List<Row>();
		List<Row> list3 = new List<Row>();
		List<Row> list4 = new List<Row>();
		foreach (ModEntry value2 in dictionary.Values)
		{
			if (!dictionary2.TryGetValue(value2.Guid, out var value))
			{
				list.Add(new Row
				{
					Guid = value2.Guid,
					Name = value2.Name,
					Host = value2,
					Status = ModStatus.MissingHere
				});
			}
			else if (value.Hash != value2.Hash)
			{
				list3.Add(new Row
				{
					Guid = value2.Guid,
					Name = value2.Name,
					Yours = value,
					Host = value2,
					Status = ModStatus.Differs
				});
			}
			else
			{
				list4.Add(new Row
				{
					Guid = value2.Guid,
					Name = value2.Name,
					Yours = value,
					Host = value2,
					Status = ModStatus.Match
				});
			}
		}
		foreach (ModEntry item in guest)
		{
			if (!dictionary.ContainsKey(item.Guid))
			{
				list2.Add(new Row
				{
					Guid = item.Guid,
					Name = item.Name,
					Yours = item,
					Status = ModStatus.MissingOnHost
				});
			}
		}
		List<Row> list5 = new List<Row>(list.Count + list2.Count + list3.Count + list4.Count);
		list5.AddRange(list);
		list5.AddRange(list2);
		list5.AddRange(list3);
		list5.AddRange(list4);
		return list5;
	}

	public static string Describe(List<Row> rows)
	{
		List<ModEntry> list = (from r in rows
			where r.Status == ModStatus.MissingHere
			select r.Host.Value).ToList();
		List<ModEntry> list2 = (from r in rows
			where r.Status == ModStatus.MissingOnHost
			select r.Yours.Value).ToList();
		List<(ModEntry, ModEntry)> list3 = (from r in rows
			where r.Status == ModStatus.Differs
			select (host: r.Host.Value, guest: r.Yours.Value)).ToList();
		if (list.Count == 0 && list2.Count == 0 && list3.Count == 0)
		{
			return null;
		}
		List<string> list4 = new List<string>();
		if (list.Count > 0)
		{
			list4.Add("you are missing " + Shorten(list.Select((ModEntry m) => m.Label)));
		}
		if (list2.Count > 0)
		{
			list4.Add("the host does not have " + Shorten(list2.Select((ModEntry m) => m.Label)));
		}
		if (list3.Count > 0)
		{
			list4.Add("different builds of " + Shorten(list3.Select(((ModEntry host, ModEntry guest) d) => d.host.Name + " (yours " + d.guest.Version + " " + Short(d.guest.Hash) + ", host " + d.host.Version + " " + Short(d.host.Hash) + ")")));
		}
		return string.Join("; ", list4);
	}

	private static string Shorten(IEnumerable<string> labels)
	{
		List<string> list = labels.ToList();
		List<string> list2 = list.Take(4).ToList();
		string text = string.Join(", ", list2);
		if (list.Count > list2.Count)
		{
			text += $" and {list.Count - list2.Count} more";
		}
		return text;
	}

	public static string Short(string hash)
	{
		if (hash.Length < 8)
		{
			return hash;
		}
		return hash.Substring(0, 8);
	}
}
