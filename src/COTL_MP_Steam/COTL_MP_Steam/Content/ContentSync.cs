using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.UI;

namespace COTL_MP_Steam.Content;

internal static class ContentSync
{
	private static List<ContentEntry> _hostEntries;

	private static List<ContentFile> _wanted;

	private static readonly List<string> ShadowedFiles = new List<string>();

	private static readonly List<string> ShadowedDirectories = new List<string>();

	private static readonly List<string> WorldFiles = new List<string>();

	private static readonly List<string> Downloaded = new List<string>();

	private static int _previousSlot = -1;

	private static int _hostSlot = -1;

	private static bool _restartNeeded;

	public static ContentReport Report { get; private set; }

	public static ContentReport LastReport { get; private set; }

	public static event Action<RemotePeer> OnGuestReady;

	public static void Register()
	{
		MpSession.Register(MsgId.ContentManifest, OnManifest);
		MpSession.Register(MsgId.ContentRequest, OnRequest);
		MpSession.Register(MsgId.ContentReady, (RemotePeer peer, NetReader _) =>
		{
			OnGuestReady?.Invoke(peer);
		});
		FileTransfer.OnFileReceived += OnFileReceived;
		FileTransfer.OnAllReceived += OnAllReceived;
		MpSession.OnStopped += Cleanup;
	}

	private static bool IsWorldState(ContentFile file)
	{
		return IsWorldState(file.RelativePath);
	}

	internal static bool IsWorldState(string relativePath)
	{
		if (!relativePath.StartsWith("CustomBaseMaps/") && !relativePath.StartsWith("CustomHubStructures/"))
		{
			return relativePath.Contains("progress_slot");
		}
		return true;
	}

	public static void HostSendManifest(RemotePeer peer)
	{
		List<ContentEntry> entries = new List<ContentEntry>();
		if (TweakerContent.Available)
		{
			string hostSkinFolder = (Plugin.ContentIncludeHostSkin.Value ? TweakerContent.HostSkinFolder() : null);
			entries = ContentManifest.Build(TweakerContent.Roots(), SaveAndLoad.SAVE_SLOT % 10, hostSkinFolder);
		}
		_hostEntries = entries;
		int slot = SaveAndLoad.SAVE_SLOT;
		MpSession.SendTo(peer, MsgId.ContentManifest, (NetWriter w) =>
		{
			w.WriteInt(slot);
			ContentManifest.Write(w, entries);
		}, reliable: true);
		MpLog.Info($"sent a content manifest with {entries.Count} entries");
	}

	private static void OnManifest(NetReader reader)
	{
		int num = reader.ReadInt();
		List<ContentEntry> list = ContentManifest.Read(reader);
		if (!MpSession.IsClient)
		{
			return;
		}
		Report = (LastReport = null);
		_previousSlot = SaveAndLoad.SAVE_SLOT;
		_hostSlot = num;
		SaveAndLoad.SAVE_SLOT = num;
		if (!TweakerContent.Available)
		{
			if (list.Count == 0)
			{
				Ready();
				return;
			}
			MpSession.SuppressNextNotice = HandshakePanel.ShowTweakerMissing();
			MpSession.Stop(Lang.Get("MP/Reason/NeedsCultTweaker"), hostGone: true);
			return;
		}
		string root = TweakerContent.Root;
		ShadowSlotFiles(root, num % 10);
		List<string> roots = (from r in TweakerContent.Roots()
			select r.Path).ToList();
		List<ContentFile> list2 = new List<ContentFile>();
		List<ContentFile> list3 = new List<ContentFile>();
		List<ContentEntry> list4 = new List<ContentEntry>();
		Dictionary<ContentFile, string> dictionary = new Dictionary<ContentFile, string>();
		foreach (ContentEntry item in list)
		{
			foreach (ContentFile file in item.Files)
			{
				if (FileTransfer.SafeTarget(root, file.RelativePath) == null)
				{
					MpLog.Warn("content: ignoring unsafe path " + file.RelativePath + " from the host");
					continue;
				}
				if (IsWorldState(file))
				{
					list2.Add(file);
					continue;
				}
				string text = ContentManifest.WhyMissing(roots, file);
				if (text != null)
				{
					dictionary[file] = text;
					MpLog.Info("content missing: " + file.RelativePath + " (" + text + ")");
					if (item.Downloadable)
					{
						list3.Add(file);
					}
					else if (!list4.Contains(item))
					{
						list4.Add(item);
					}
				}
			}
		}
		Report = (LastReport = ContentReport.Build(list, dictionary));
		if (list4.Count > 0)
		{
			List<string> values = list4.Select((ContentEntry e) => e.Owner).Distinct().Take(5)
				.ToList();
			List<string> values2 = list4.Select((ContentEntry e) => e.Category + "/" + e.Name).Take(5).ToList();
			MpSession.SuppressNextNotice = HandshakePanel.ShowInstall(Report);
			MpSession.Stop(Lang.Get("MP/Reason/NeedsMod", string.Join(", ", values), string.Join(", ", values2)), hostGone: true);
			return;
		}
		if (list3.Count == 0)
		{
			MpLog.Info("all of the host's CultTweaker content is present");
			_wanted = list2;
			_restartNeeded = false;
			if (list2.Count == 0)
			{
				Ready();
				HandshakePanel.ShowReceivingSave(Report);
			}
			else
			{
				Accept();
				HandshakePanel.ShowFetching(Report);
			}
			return;
		}
		if (!Plugin.ContentDownloadEnabled.Value)
		{
			MpSession.Stop(Lang.Get("MP/Reason/DownloadsDisabled"), hostGone: true);
			return;
		}
		HashSet<string> missingSet = new HashSet<string>(list3.Select((ContentFile f) => f.RelativePath));
		List<ContentEntry> list5 = list.Where((ContentEntry e) => e.Downloadable && e.Files.Any((ContentFile f) => missingSet.Contains(f.RelativePath))).ToList();
		long num2 = list3.Sum((ContentFile f) => f.Size);
		_restartNeeded = list5.Any((ContentEntry e) => e.NeedsRestart);
		_wanted = list2.Concat(list3).ToList();
		MpLog.Info(string.Format("asking to download {0} item(s), {1:0.#} MB: {2}", list5.Count, (float)(num2 / 1024) / 1024f, string.Join(", ", list5.Select((ContentEntry e) => e.Category + "/" + e.Name))));
		if (!HandshakePanel.ShowDownloads(Report, Accept, () =>
		{
			MpSession.Stop("content download declined");
		}))
		{
			MpSession.Stop("could not show the download prompt", hostGone: true);
		}
	}

	private static void ShadowSlotFiles(string root, int slot)
	{
		ShadowFile(Path.Combine(root, "CustomBaseMaps", $"base_slot{slot}.json"));
		ShadowFile(Path.Combine(root, "CustomWorldMaps", $"progress_slot{slot}.json"));
		ShadowDirectory(Path.Combine(root, "CustomHubStructures", $"slot{slot}"));
	}

	private static void ShadowFile(string path)
	{
		if (!File.Exists(path))
		{
			return;
		}
		try
		{
			string text = path + ".mpbak";
			if (File.Exists(text))
			{
				File.Delete(text);
			}
			File.Move(path, text);
			ShadowedFiles.Add(path);
		}
		catch (Exception ex)
		{
			MpLog.Warn("could not set aside " + path + ": " + ex.Message);
		}
	}

	private static void ShadowDirectory(string path)
	{
		if (!Directory.Exists(path))
		{
			return;
		}
		try
		{
			string text = path + ".mpbak";
			if (Directory.Exists(text))
			{
				Directory.Delete(text, recursive: true);
			}
			Directory.Move(path, text);
			ShadowedDirectories.Add(path);
		}
		catch (Exception ex)
		{
			MpLog.Warn("could not set aside " + path + ": " + ex.Message);
		}
	}

	private static void Accept()
	{
		if (!MpSession.IsClient || _wanted == null)
		{
			return;
		}
		string root = TweakerContent.Root;
		long num = _wanted.Sum((ContentFile f) => f.Size);
		FileTransfer.ExpectFiles(root, _wanted.Select((ContentFile f) => f.RelativePath), num, _wanted.Count);
		Report?.BeginDownload(_wanted.Count, num);
		List<string> paths = _wanted.Select((ContentFile f) => f.RelativePath).ToList();
		MpSession.Send(MsgId.ContentRequest, (NetWriter w) =>
		{
			w.WriteUShort((ushort)paths.Count);
			foreach (string item in paths)
			{
				w.WriteString(item);
			}
		}, reliable: true);
	}

	private static void OnRequest(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		List<string> list = new List<string>(num);
		for (int i = 0; i < num; i++)
		{
			list.Add(reader.ReadString());
		}
		if (!MpSession.IsHost || _hostEntries == null)
		{
			return;
		}
		HashSet<string> hashSet = new HashSet<string>(from f in _hostEntries.Where((ContentEntry e) => e.Downloadable).SelectMany((ContentEntry e) => e.Files)
			select f.RelativePath);
		string root = TweakerContent.Root;
		int num2 = 0;
		foreach (string item in list)
		{
			if (hashSet.Contains(item))
			{
				FileTransfer.Send(Path.Combine(root, item.Replace('/', Path.DirectorySeparatorChar)), item);
				num2++;
			}
		}
		FileTransfer.FinishWhenSent();
		MpLog.Info($"guest asked for {list.Count} file(s); sending {num2}");
	}

	private static void OnFileReceived(string relative)
	{
		Downloaded.Add(relative);
		Report?.MarkReceived(relative);
		if (IsWorldState(new ContentFile
		{
			RelativePath = relative
		}))
		{
			WorldFiles.Add(Path.Combine(TweakerContent.Root, relative.Replace('/', Path.DirectorySeparatorChar)));
			return;
		}
		ContentFile contentFile = _wanted?.Find((ContentFile f) => f.RelativePath == relative);
		if (contentFile != null)
		{
			DownloadRecord.Remember(relative, contentFile.Hash);
		}
	}

	private static void OnAllReceived()
	{
		if (!MpSession.IsClient)
		{
			return;
		}
		MpLog.Info($"received {Downloaded.Count} file(s)");
		Report?.Finish(FileTransfer.TotalReceived, FileTransfer.FilesReceived, FileTransfer.Incomplete);
		DownloadRecord.Save();
		if (FileTransfer.Incomplete > 0)
		{
			MpSession.SuppressNextNotice = HandshakePanel.ShowIncomplete(Report);
			MpSession.Stop(Lang.Get("MP/Reason/DownloadIncomplete", FileTransfer.Incomplete), hostGone: true);
			return;
		}
		try
		{
			if (Downloaded.Any((string p) => p.StartsWith("CustomDungeonMaps/")))
			{
				TweakerContent.ActivateDungeonMaps();
			}
			foreach (string item in (from p in Downloaded
				where p.StartsWith("FollowerSkins/")
				select p.Split('/')[1]).Distinct())
			{
				TweakerContent.ReloadFollowerSkin(item);
			}
			if (Downloaded.Any((string p) => p.StartsWith("FollowerSpines/")) && TweakerContent.SupportsLooks)
			{
				TweakerContent.ReloadFollowerWardrobe();
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("activation problem: " + ex.Message);
		}
		if (_restartNeeded)
		{
			MpSession.PendingByeReason = new ByeReason(ByeCode.RestartingForContent, Report?.ByeDetail ?? $"{Downloaded.Count} file(s)");
			MpSession.SuppressNextNotice = HandshakePanel.ShowRestart(Report);
			MpSession.Stop(Lang.Get("MP/Reason/RestartAfterDownload"), hostGone: true);
		}
		else
		{
			HandshakePanel.DownloadFinished();
			Ready();
		}
	}

	private static void Ready()
	{
		MpSession.Send(MsgId.ContentReady, (NetWriter _) =>
		{
		}, reliable: true);
	}

	private static void Cleanup()
	{
		if (_previousSlot >= 0)
		{
			SaveAndLoad.SAVE_SLOT = _previousSlot;
			_previousSlot = -1;
		}
		foreach (string worldFile in WorldFiles)
		{
			try
			{
				if (File.Exists(worldFile))
				{
					File.Delete(worldFile);
				}
			}
			catch (Exception ex)
			{
				MpLog.Warn("could not remove " + worldFile + ": " + ex.Message);
			}
		}
		if (_hostSlot >= 0 && TweakerContent.Available)
		{
			string hubDir = Path.Combine(TweakerContent.Root, "CustomHubStructures", $"slot{_hostSlot % 10}");
			try
			{
				if (WorldFiles.Any((string p) => p.StartsWith(hubDir)) && Directory.Exists(hubDir))
				{
					Directory.Delete(hubDir, recursive: true);
				}
			}
			catch (Exception ex2)
			{
				MpLog.Warn("could not remove " + hubDir + ": " + ex2.Message);
			}
		}
		foreach (string shadowedFile in ShadowedFiles)
		{
			try
			{
				string text = shadowedFile + ".mpbak";
				if (File.Exists(text))
				{
					if (File.Exists(shadowedFile))
					{
						File.Delete(shadowedFile);
					}
					File.Move(text, shadowedFile);
				}
			}
			catch (Exception ex3)
			{
				MpLog.Warn("could not restore " + shadowedFile + ": " + ex3.Message);
			}
		}
		foreach (string shadowedDirectory in ShadowedDirectories)
		{
			try
			{
				string text2 = shadowedDirectory + ".mpbak";
				if (Directory.Exists(text2))
				{
					if (Directory.Exists(shadowedDirectory))
					{
						Directory.Delete(shadowedDirectory, recursive: true);
					}
					Directory.Move(text2, shadowedDirectory);
				}
			}
			catch (Exception ex4)
			{
				MpLog.Warn("could not restore " + shadowedDirectory + ": " + ex4.Message);
			}
		}
		ShadowedFiles.Clear();
		ShadowedDirectories.Clear();
		WorldFiles.Clear();
		Downloaded.Clear();
		_hostEntries = null;
		_wanted = null;
		Report = null;
		_hostSlot = -1;
		_restartNeeded = false;
	}
}
