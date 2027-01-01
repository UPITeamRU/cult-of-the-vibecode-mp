using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx.Bootstrap;
using COTL_MP_Steam.Content;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.UI;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class EditorSync
{
	private sealed class Outgoing
	{
		public byte Channel;

		public byte[] Data;

		public int Id;

		public int Sent;

		public bool Begun;
	}

	private sealed class Incoming
	{
		public byte Channel;

		public byte[] Data;

		public int Received;
	}

	private sealed class Expected
	{
		public long Size;

		public string Hash;
	}

	private const int RequiredContract = 1;

	private const int InlineLimit = 204800;

	private const int ChunkBytes = 196608;

	private const int MaxPendingBytes = 786432;

	private const int MaxUnreliableBytes = 1100;

	private const int MaxBlobBytes = 67108864;

	private const int MaxOpenBlobs = 4;

	private const string EditorNetTypeName = "CustomSpineLoader.MapEditor.Net.EditorNet";

	private static readonly Queue<Outgoing> Pending = new Queue<Outgoing>();

	private static readonly Dictionary<int, Incoming> Blobs = new Dictionary<int, Incoming>();

	private static readonly Dictionary<string, Expected> ExpectedFiles = new Dictionary<string, Expected>(StringComparer.OrdinalIgnoreCase);

	private static readonly HashSet<byte> SentChannels = new HashSet<byte>();

	private static readonly HashSet<byte> SeenChannels = new HashSet<byte>();

	private static int _nextBlobId;

	private static long _bytesSent;

	private static long _bytesReceived;

	private static int _blobsSent;

	private static int _blobsReceived;

	private static int _filesShipped;

	private static int _filesReceived;

	private const int ObjectIdContract = 2;

	private const int ObjectIdParentDepth = 3;

	private const int ChromeInsetContract = 3;

	private const int ChromeInsetPixelContract = 4;

	private const int ChromeInsetTopContract = 5;

	public static bool Installed { get; private set; }

	public static int Contract { get; private set; } = -1;

	public static float ChromeInsetTopPixels
	{
		get
		{
			if (!Installed || Contract < 5)
			{
				return 0f;
			}
			try
			{
				return EditorBridge.ChromeInsetTopPixels();
			}
			catch (Exception e)
			{
				Disable("chrome top inset", e);
				return 0f;
			}
		}
	}

	public static float ChromeInsetBottomPixels
	{
		get
		{
			if (!Installed || Contract < 3)
			{
				return 0f;
			}
			try
			{
				if (Contract >= 4)
				{
					return EditorBridge.ChromeInsetBottomPixels();
				}
				float num = EditorBridge.ChromeInsetBottom();
				return (num <= 0f) ? 0f : (num * Mathf.Sqrt((float)Screen.width / 1920f * ((float)Screen.height / 1080f)));
			}
			catch (Exception e)
			{
				Disable("chrome inset", e);
				return 0f;
			}
		}
	}

	private static bool Verbose
	{
		get
		{
			if (Plugin.EditorSyncVerbose != null)
			{
				return Plugin.EditorSyncVerbose.Value;
			}
			return false;
		}
	}

	public static bool PausesTime
	{
		get
		{
			if (!Installed)
			{
				return false;
			}
			try
			{
				return EditorBridge.PausesTime();
			}
			catch (Exception e)
			{
				Disable("time hold", e);
				return false;
			}
		}
	}

	public static bool RemoteEditing
	{
		get
		{
			if (!Installed || !MpSession.Connected)
			{
				return false;
			}
			try
			{
				return EditorBridge.RemoteOpen();
			}
			catch (Exception e)
			{
				Disable("status", e);
				return false;
			}
		}
	}

	public static string ObjectId(GameObject go)
	{
		if (!Installed || Contract < 2 || go == null)
		{
			return null;
		}
		try
		{
			Transform transform = go.transform;
			int num = 0;
			while (transform != null && num <= 3)
			{
				string text = EditorBridge.ObjectId(transform.gameObject);
				if (!string.IsNullOrEmpty(text))
				{
					return text;
				}
				num++;
				transform = transform.parent;
			}
		}
		catch (Exception e)
		{
			Disable("object id", e);
		}
		return null;
	}

	public static void Register()
	{
		MpSession.Register(MsgId.EditorData, (NetReader reader) =>
		{
			OnData(reader, "reliable");
		});
		MpSession.Register(MsgId.EditorLive, (NetReader reader) =>
		{
			OnData(reader, "unreliable");
		});
		MpSession.Register(MsgId.EditorBlobBegin, OnBlobBegin);
		MpSession.Register(MsgId.EditorBlobChunk, OnBlobChunk);
		MpSession.Register(MsgId.EditorBlobEnd, OnBlobEnd);
		MpSession.Register(MsgId.EditorFiles, OnFiles);
		FileTransfer.OnFileReceived += OnFileReceived;
		MpSession.OnTick += Tick;
		MpSession.OnStopped += Stop;
		Install();
	}

	private static void Install()
	{
		if (!TweakerContent.Available)
		{
			MpLog.Info("editor: CultTweaker is not installed; editor sync off");
			return;
		}
		try
		{
			int num = ContractVersion();
			if (num < 1)
			{
				MpLog.Info("editor sync off: CultTweaker " + TweakerVersion() + " predates the editor contract");
				return;
			}
			EditorBridge.Install();
			Installed = true;
			Contract = num;
			MpLog.Info(string.Format("editor: link installed into CultTweaker {0} (contract {1}{2})", TweakerVersion(), num, (num >= 2) ? ", enemies matched by editor id" : ""));
		}
		catch (Exception ex)
		{
			MpLog.Warn("editor: link not installed into CultTweaker " + TweakerVersion() + ": " + ex.Message);
		}
	}

	private static int ContractVersion()
	{
		if (!Chainloader.PluginInfos.TryGetValue("InfernoDragon0.cotl.CustomSpineLoader", out var value) || value.Instance == null)
		{
			return -1;
		}
		object obj = (value.Instance.GetType().Assembly.GetType("CustomSpineLoader.MapEditor.Net.EditorNet")?.GetField("ContractVersion", BindingFlags.Static | BindingFlags.Public))?.GetRawConstantValue();
		if (obj is int)
		{
			return (int)obj;
		}
		return -1;
	}

	private static string TweakerVersion()
	{
		if (!Chainloader.PluginInfos.TryGetValue("InfernoDragon0.cotl.CustomSpineLoader", out var value))
		{
			return "?";
		}
		return value.Metadata.Version.ToString();
	}

	private static void Disable(string what, Exception e)
	{
		if (Installed)
		{
			Installed = false;
			MpLog.Warn("editor: " + what + " failed; editor sync off for this run: " + e.Message);
		}
	}

	internal static void Enqueue(byte channel, byte[] payload, bool reliable)
	{
		if (!MpSession.Connected || payload == null)
		{
			return;
		}
		if (!reliable)
		{
			if (payload.Length + 2 <= 1100)
			{
				MpSession.Send(MsgId.EditorLive, (NetWriter w) =>
				{
					w.WriteByte(channel);
					w.WriteBytes(payload, 0, payload.Length);
				}, reliable: false);
				_bytesSent += payload.Length;
				if (SentChannels.Add(channel) || Verbose)
				{
					MpLog.Info($"editor: sent channel {channel}, {payload.Length} bytes, unreliable");
				}
				return;
			}
			MpLog.Info($"editor: channel {channel} asked for {payload.Length} unreliable bytes; sent reliable instead");
		}
		Pending.Enqueue(new Outgoing
		{
			Channel = channel,
			Data = payload
		});
		Pump();
	}

	private static void Pump()
	{
		int num = 4;
		while (num > 0 && Pending.Count > 0 && MpSession.Connected)
		{
			Outgoing outgoing = Pending.Peek();
			byte channel = outgoing.Channel;
			byte[] data = outgoing.Data;
			if (data.Length <= 204800)
			{
				MpSession.Send(MsgId.EditorData, (NetWriter w) =>
				{
					w.WriteByte(channel);
					w.WriteBytes(data, 0, data.Length);
				}, reliable: true, bulk: true);
				_bytesSent += data.Length;
				if (SentChannels.Add(channel) || Verbose)
				{
					MpLog.Info($"editor: sent channel {channel}, {data.Length} bytes, reliable");
				}
				Pending.Dequeue();
				num--;
				continue;
			}
			if (!outgoing.Begun)
			{
				outgoing.Begun = true;
				outgoing.Id = ++_nextBlobId;
				int id = outgoing.Id;
				int total = data.Length;
				MpSession.Send(MsgId.EditorBlobBegin, (NetWriter w) =>
				{
					w.WriteInt(id);
					w.WriteByte(channel);
					w.WriteInt(total);
				}, reliable: true, bulk: true);
				SentChannels.Add(channel);
				MpLog.Info($"editor: blob {id} begin, channel {channel}, {Size(total)}");
			}
			if (MpSession.PendingReliableBytes() > 786432)
			{
				break;
			}
			int offset = outgoing.Sent;
			int count = Math.Min(196608, data.Length - offset);
			int blobId = outgoing.Id;
			MpSession.Send(MsgId.EditorBlobChunk, (NetWriter w) =>
			{
				w.WriteInt(blobId);
				w.WriteInt(offset);
				w.WriteBytes(data, offset, count);
			}, reliable: true, bulk: true);
			outgoing.Sent += count;
			_bytesSent += count;
			num--;
			if (Verbose)
			{
				MpLog.Info($"editor: blob {blobId} chunk at {offset}, {count} bytes");
			}
			if (outgoing.Sent >= data.Length)
			{
				MpSession.Send(MsgId.EditorBlobEnd, (NetWriter w) =>
				{
					w.WriteInt(blobId);
				}, reliable: true, bulk: true);
				_blobsSent++;
				MpLog.Info($"editor: blob {blobId} end, {Size(data.Length)} sent");
				Pending.Dequeue();
			}
		}
	}

	private static void Tick()
	{
		if (!MpSession.Connected)
		{
			return;
		}
		Pump();
		if (!Installed)
		{
			return;
		}
		try
		{
			EditorBridge.SetOverlay(ChatBox.Typing, ChatBox.Visible);
		}
		catch (Exception e)
		{
			Disable("overlay flags", e);
		}
	}

	private static void OnData(NetReader reader, string how)
	{
		byte channel = reader.ReadByte();
		byte[] payload = reader.ReadBytes();
		Deliver(channel, payload, how);
	}

	private static void Deliver(byte channel, byte[] payload, string how)
	{
		_bytesReceived += payload.Length;
		bool flag = SeenChannels.Add(channel);
		if (flag || Verbose)
		{
			MpLog.Info($"editor: received channel {channel}, {payload.Length} bytes, {how}");
		}
		if (!Installed)
		{
			if (flag)
			{
				MpLog.Info($"editor: no link here; channel {channel} ignored");
			}
			return;
		}
		try
		{
			EditorBridge.Receive(channel, payload);
		}
		catch (Exception e)
		{
			Disable($"handing channel {channel} to CultTweaker", e);
		}
	}

	private static void OnBlobBegin(NetReader reader)
	{
		int num = reader.ReadInt();
		byte b = reader.ReadByte();
		int num2 = reader.ReadInt();
		if (num2 <= 0 || num2 > 67108864)
		{
			MpLog.Warn($"editor: blob {num} on channel {b} announces {num2} bytes; refused");
			return;
		}
		if (!Blobs.ContainsKey(num) && Blobs.Count >= 4)
		{
			MpLog.Warn($"editor: blob {num} refused; {Blobs.Count} blobs are still open");
			return;
		}
		Blobs[num] = new Incoming
		{
			Channel = b,
			Data = new byte[num2]
		};
		MpLog.Info($"editor: blob {num} begin, channel {b}, {Size(num2)}");
	}

	private static void OnBlobChunk(NetReader reader)
	{
		int num = reader.ReadInt();
		int num2 = reader.ReadInt();
		byte[] array = reader.ReadBytes();
		if (!Blobs.TryGetValue(num, out var value))
		{
			return;
		}
		if (num2 < 0 || num2 + array.Length > value.Data.Length)
		{
			MpLog.Warn($"editor: blob {num} chunk at {num2} ({array.Length} bytes) is out of range; blob dropped");
			Blobs.Remove(num);
			return;
		}
		Buffer.BlockCopy(array, 0, value.Data, num2, array.Length);
		value.Received += array.Length;
		if (Verbose)
		{
			MpLog.Info($"editor: blob {num} chunk at {num2}, {array.Length} bytes");
		}
	}

	private static void OnBlobEnd(NetReader reader)
	{
		int num = reader.ReadInt();
		if (!Blobs.TryGetValue(num, out var value))
		{
			MpLog.Warn($"editor: blob {num} ended but was never begun here");
			return;
		}
		Blobs.Remove(num);
		if (value.Received != value.Data.Length)
		{
			MpLog.Warn($"editor: blob {num} reassembly incomplete: {value.Received} of {value.Data.Length} bytes; dropped");
			return;
		}
		_blobsReceived++;
		MpLog.Info($"editor: blob {num} end, {Size(value.Data.Length)} reassembled");
		Deliver(value.Channel, value.Data, "blob");
	}

	internal static void Ship(IReadOnlyList<string> relativePaths)
	{
		if (!MpSession.IsHost || !MpSession.Connected || relativePaths == null)
		{
			return;
		}
		string root = TweakerContent.Root;
		if (root == null)
		{
			return;
		}
		List<KeyValuePair<string, Expected>> files = new List<KeyValuePair<string, Expected>>();
		foreach (string relativePath in relativePaths)
		{
			if (string.IsNullOrEmpty(relativePath))
			{
				continue;
			}
			string text = relativePath.Replace('\\', '/').TrimStart('/');
			if (FileTransfer.SafeTarget(root, text) == null)
			{
				MpLog.Warn("editor: not shipping " + text + "; guests refuse that path or file type");
				continue;
			}
			string text2 = Path.Combine(root, text.Replace('/', Path.DirectorySeparatorChar));
			if (!File.Exists(text2))
			{
				MpLog.Warn("editor: asked to ship " + text + " but it is not on disk");
				continue;
			}
			try
			{
				files.Add(new KeyValuePair<string, Expected>(text, new Expected
				{
					Size = new FileInfo(text2).Length,
					Hash = ContentManifest.HashFile(text2)
				}));
			}
			catch (Exception ex)
			{
				MpLog.Warn("editor: could not read " + text + " for shipping: " + ex.Message);
			}
		}
		if (files.Count == 0)
		{
			return;
		}
		MpSession.Send(MsgId.EditorFiles, (NetWriter w) =>
		{
			w.WriteUShort((ushort)files.Count);
			foreach (KeyValuePair<string, Expected> item in files)
			{
				w.WriteString(item.Key);
				w.WriteLong(item.Value.Size);
				w.WriteString(item.Value.Hash);
			}
		}, reliable: true, bulk: true);
		List<string> list = new List<string>();
		foreach (KeyValuePair<string, Expected> item2 in files)
		{
			FileTransfer.Send(Path.Combine(root, item2.Key.Replace('/', Path.DirectorySeparatorChar)), item2.Key);
			list.Add(item2.Key);
		}
		_filesShipped += files.Count;
		MpLog.Info(string.Format("editor: shipping {0} file(s) to {1}: {2}", files.Count, MpSession.PeerName, string.Join(", ", list)));
	}

	private static void OnFiles(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		List<KeyValuePair<string, Expected>> list = new List<KeyValuePair<string, Expected>>(num);
		for (int i = 0; i < num; i++)
		{
			string key = reader.ReadString();
			long size = reader.ReadLong();
			string hash = reader.ReadString();
			list.Add(new KeyValuePair<string, Expected>(key, new Expected
			{
				Size = size,
				Hash = hash
			}));
		}
		if (!MpSession.IsClient)
		{
			return;
		}
		if (!TweakerContent.Available)
		{
			MpLog.Info($"editor: {MpSession.PeerName} saved {num} file(s) but CultTweaker is not installed here; ignored");
			return;
		}
		string root = TweakerContent.Root;
		long num2 = 0L;
		int num3 = 0;
		foreach (KeyValuePair<string, Expected> item in list)
		{
			if (FileTransfer.SafeTarget(root, item.Key) == null)
			{
				MpLog.Warn("editor: refusing " + item.Key + " from " + MpSession.PeerName);
				continue;
			}
			ExpectedFiles[item.Key] = item.Value;
			num2 += item.Value.Size;
			num3++;
		}
		FileTransfer.ExpectFiles(root, new List<string>(ExpectedFiles.Keys), num2, num3);
		MpLog.Info($"editor: {MpSession.PeerName} saved {num} file(s); receiving {Size(num2)}");
	}

	private static void OnFileReceived(string relative)
	{
		if (!ExpectedFiles.TryGetValue(relative, out var value))
		{
			return;
		}
		ExpectedFiles.Remove(relative);
		_filesReceived++;
		if (ContentSync.IsWorldState(relative))
		{
			MpLog.Info("editor: received " + relative + " (world state, removed when leaving)");
			return;
		}
		string text = null;
		try
		{
			string root = TweakerContent.Root;
			if (root != null)
			{
				text = ContentManifest.HashFile(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("editor: could not hash " + relative + ": " + ex.Message);
		}
		if (text != null && text == value.Hash)
		{
			DownloadRecord.Remember(relative, text);
			DownloadRecord.Save();
			MpLog.Info("editor: received " + relative + " and recorded it as the host's copy");
		}
		else
		{
			MpLog.Warn("editor: received " + relative + " but its hash does not match the host's; not recorded");
		}
	}

	private static void Stop()
	{
		if (Installed)
		{
			try
			{
				EditorBridge.SessionEnded();
				EditorBridge.SetOverlay(typing: false, visible: false);
			}
			catch (Exception ex)
			{
				MpLog.Warn("editor: telling CultTweaker the session ended failed: " + ex.Message);
			}
		}
		if (_bytesSent + _bytesReceived > 0 || _filesShipped + _filesReceived > 0)
		{
			MpLog.Info($"editor: link down; {Size(_bytesSent)} sent, {Size(_bytesReceived)} received, {_blobsSent + _blobsReceived} blob(s), {_filesShipped} file(s) shipped, {_filesReceived} received");
		}
		Pending.Clear();
		Blobs.Clear();
		ExpectedFiles.Clear();
		SentChannels.Clear();
		SeenChannels.Clear();
		_bytesSent = (_bytesReceived = 0L);
		_blobsSent = (_blobsReceived = (_filesShipped = (_filesReceived = 0)));
	}

	private static string Size(long bytes)
	{
		if (bytes < 1024)
		{
			return $"{bytes} bytes";
		}
		if (bytes < 1048576)
		{
			return $"{(float)bytes / 1024f:0.#} KB";
		}
		return $"{(float)bytes / 1048576f:0.##} MB";
	}
}
