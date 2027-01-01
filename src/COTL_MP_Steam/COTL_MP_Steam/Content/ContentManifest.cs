using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using COTL_MP_Steam.Net;

namespace COTL_MP_Steam.Content;

internal static class ContentManifest
{
	private static readonly string[] LiveFolders = new string[6] { "CustomNodeBlueprints", "CustomLevelBlueprints", "CustomDungeonMaps", "CustomWorldMaps", "FollowerSkins", "FollowerSpines" };

	private static readonly string[] RestartFolders = new string[8] { "CustomStructures", "CustomInventoryItems", "CustomMeals", "CustomTarotCards", "CustomEnemies", "CustomNpcs", "CustomShapeProfiles", "BuildingOverrides" };

	public static List<ContentEntry> Build(List<ContentRoot> roots, int slot, string hostSkinFolder)
	{
		List<ContentEntry> list = new List<ContentEntry>();
		foreach (ContentRoot root in roots)
		{
			if (string.IsNullOrEmpty(root.Path) || !Directory.Exists(root.Path))
			{
				continue;
			}
			string[] liveFolders = LiveFolders;
			foreach (string folder in liveFolders)
			{
				AddFolder(list, root, folder, optional: false, restart: false);
			}
			liveFolders = RestartFolders;
			foreach (string folder2 in liveFolders)
			{
				AddFolder(list, root, folder2, optional: false, restart: true);
			}
			if (string.IsNullOrEmpty(root.Owner))
			{
				AddSingleFile(list, root, "CustomBaseMaps", $"base_slot{slot}.json", optional: false);
				AddDirectory(list, root, "CustomHubStructures", $"slot{slot}", optional: false, restart: false);
				AddSingleFile(list, root, "CustomWorldMaps", $"progress_slot{slot}.json", optional: false);
				if (!string.IsNullOrEmpty(hostSkinFolder))
				{
					AddDirectory(list, root, "PlayerSkins", hostSkinFolder, optional: true, restart: true);
				}
			}
		}
		return list;
	}

	private static void AddFolder(List<ContentEntry> entries, ContentRoot root, string folder, bool optional, bool restart)
	{
		string path = Path.Combine(root.Path, folder);
		if (!Directory.Exists(path))
		{
			return;
		}
		string[] files = Directory.GetFiles(path, "*.json", SearchOption.TopDirectoryOnly);
		foreach (string text in files)
		{
			if (!Path.GetFileName(text).StartsWith("progress_slot", StringComparison.OrdinalIgnoreCase))
			{
				ContentEntry contentEntry = new ContentEntry
				{
					Category = folder,
					Name = Path.GetFileNameWithoutExtension(text),
					Owner = root.Owner,
					Optional = optional,
					NeedsRestart = restart
				};
				contentEntry.Files.Add(Describe(root.Path, text));
				entries.Add(contentEntry);
			}
		}
		files = Directory.GetDirectories(path);
		foreach (string path2 in files)
		{
			AddDirectory(entries, root, folder, Path.GetFileName(path2), optional, restart);
		}
	}

	private static void AddDirectory(List<ContentEntry> entries, ContentRoot root, string folder, string name, bool optional, bool restart)
	{
		string path = Path.Combine(root.Path, folder, name);
		if (!Directory.Exists(path))
		{
			return;
		}
		ContentEntry contentEntry = new ContentEntry
		{
			Category = folder,
			Name = name,
			Owner = root.Owner,
			Optional = optional,
			NeedsRestart = restart
		};
		string[] files = Directory.GetFiles(path, "*", SearchOption.AllDirectories);
		foreach (string text in files)
		{
			if (!text.Contains(".ctcache") && !text.EndsWith(".mpbak") && !text.EndsWith(".mpdownload") && (!(folder == "CustomNodeBlueprints") || !text.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) && FileTransfer.SafeTarget(root.Path, Relative(root.Path, text)) != null)
			{
				contentEntry.Files.Add(Describe(root.Path, text));
			}
		}
		if (contentEntry.Files.Count > 0)
		{
			entries.Add(contentEntry);
		}
	}

	private static void AddSingleFile(List<ContentEntry> entries, ContentRoot root, string folder, string fileName, bool optional)
	{
		string text = Path.Combine(root.Path, folder, fileName);
		if (File.Exists(text))
		{
			ContentEntry contentEntry = new ContentEntry
			{
				Category = folder,
				Name = fileName,
				Owner = root.Owner,
				Optional = optional
			};
			contentEntry.Files.Add(Describe(root.Path, text));
			entries.Add(contentEntry);
		}
	}

	private static ContentFile Describe(string root, string file)
	{
		return new ContentFile
		{
			RelativePath = Relative(root, file),
			Size = new FileInfo(file).Length,
			Hash = HashFile(file)
		};
	}

	private static string Relative(string root, string file)
	{
		return file.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/');
	}

	public static string HashFile(string file)
	{
		using MD5 mD = MD5.Create();
		using FileStream inputStream = File.OpenRead(file);
		return BitConverter.ToString(mD.ComputeHash(inputStream)).Replace("-", "").ToLowerInvariant();
	}

	public static void Write(NetWriter writer, List<ContentEntry> entries)
	{
		writer.WriteUShort((ushort)entries.Count);
		foreach (ContentEntry entry in entries)
		{
			writer.WriteString(entry.Category);
			writer.WriteString(entry.Name);
			writer.WriteString(entry.Owner ?? "");
			writer.WriteBool(entry.Optional);
			writer.WriteBool(entry.NeedsRestart);
			writer.WriteUShort((ushort)entry.Files.Count);
			foreach (ContentFile file in entry.Files)
			{
				writer.WriteString(file.RelativePath);
				writer.WriteLong(file.Size);
				writer.WriteString(file.Hash);
			}
		}
	}

	public static List<ContentEntry> Read(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		List<ContentEntry> list = new List<ContentEntry>(num);
		for (int i = 0; i < num; i++)
		{
			ContentEntry contentEntry = new ContentEntry
			{
				Category = reader.ReadString(),
				Name = reader.ReadString(),
				Owner = reader.ReadString(),
				Optional = reader.ReadBool(),
				NeedsRestart = reader.ReadBool()
			};
			ushort num2 = reader.ReadUShort();
			for (int j = 0; j < num2; j++)
			{
				contentEntry.Files.Add(new ContentFile
				{
					RelativePath = reader.ReadString(),
					Size = reader.ReadLong(),
					Hash = reader.ReadString()
				});
			}
			list.Add(contentEntry);
		}
		return list;
	}

	public static bool IsPresent(IEnumerable<string> roots, ContentFile file)
	{
		return WhyMissing(roots, file) == null;
	}

	public static string WhyMissing(IEnumerable<string> roots, ContentFile file)
	{
		string result = "not found";
		foreach (string root in roots)
		{
			string text = Path.Combine(root, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
			if (!File.Exists(text))
			{
				continue;
			}
			long length = new FileInfo(text).Length;
			if (length != file.Size)
			{
				result = $"size {length} here, {file.Size} on the host";
				continue;
			}
			string text2 = HashFile(text);
			if (text2 == file.Hash)
			{
				return null;
			}
			if (DownloadRecord.Matches(file.RelativePath, file.Hash))
			{
				return null;
			}
			result = "hash " + text2.Substring(0, 8) + " here, " + file.Hash.Substring(0, 8) + " on the host";
		}
		return result;
	}
}
