using System;
using System.Collections.Generic;
using System.IO;
using COTL_MP_Steam.Session;

namespace COTL_MP_Steam.Net;

internal static class FileTransfer
{
	private sealed class Outgoing
	{
		public string AbsolutePath;

		public string RelativePath;

		public FileStream Stream;

		public long Size;

		public long Sent;

		public int Id;
	}

	private sealed class Incoming
	{
		public string RelativePath;

		public string TempPath;

		public string FinalPath;

		public FileStream Stream;

		public long Size;

		public long Received;
	}

	private const int ChunkBytes = 196608;

	private const int MaxPendingBytes = 786432;

	private static readonly Queue<Outgoing> Queue = new Queue<Outgoing>();

	private static Outgoing _current;

	private static int _nextId;

	private static bool _sendDoneWhenEmpty;

	private static readonly Dictionary<int, Incoming> Receiving = new Dictionary<int, Incoming>();

	private static readonly HashSet<string> Expected = new HashSet<string>();

	private static string _root;

	private static readonly HashSet<string> SafeExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".json", ".png", ".atlas", ".skel", ".spine", ".txt", ".wav", ".ogg", ".mp3", ".mp4" };

	public static long TotalToSend { get; private set; }

	public static long TotalSent { get; private set; }

	public static long TotalToReceive { get; private set; }

	public static long TotalReceived { get; private set; }

	public static int Incomplete { get; private set; }

	public static string CurrentFile { get; private set; } = "";

	public static int FilesReceived { get; private set; }

	public static int FilesExpected { get; private set; }

	public static bool Busy
	{
		get
		{
			if (_current == null && Queue.Count <= 0)
			{
				return Receiving.Count > 0;
			}
			return true;
		}
	}

	public static event Action<string> OnFileReceived;

	public static event Action OnAllReceived;

	public static void Register()
	{
		MpSession.Register(MsgId.FileBegin, OnBegin);
		MpSession.Register(MsgId.FileChunk, OnChunk);
		MpSession.Register(MsgId.FileEnd, OnEnd);
		MpSession.Register(MsgId.FilesDone, (NetReader _) =>
		{
			OnAllReceived?.Invoke();
		});
		MpSession.OnTick += Pump;
		MpSession.OnStopped += Reset;
	}

	public static string SafeTarget(string root, string relative)
	{
		if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(relative))
		{
			return null;
		}
		if (relative.Contains("..") || relative.Contains(":") || relative.StartsWith("/") || relative.StartsWith("\\"))
		{
			return null;
		}
		if (!SafeExtensions.Contains(Path.GetExtension(relative)))
		{
			return null;
		}
		try
		{
			if (Path.IsPathRooted(relative))
			{
				return null;
			}
			string text = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
			string fullPath = Path.GetFullPath(Path.Combine(text, relative.Replace('/', Path.DirectorySeparatorChar)));
			return fullPath.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? fullPath : null;
		}
		catch
		{
			return null;
		}
	}

	public static void ExpectFiles(string root, IEnumerable<string> relativePaths, long totalBytes, int fileCount)
	{
		_root = root;
		foreach (string relativePath in relativePaths)
		{
			Expected.Add(relativePath);
		}
		TotalToReceive = totalBytes;
		TotalReceived = 0L;
		FilesExpected = fileCount;
		FilesReceived = 0;
		CurrentFile = "";
	}

	public static void Send(string absolutePath, string relativePath)
	{
		FileInfo fileInfo = new FileInfo(absolutePath);
		if (fileInfo.Exists)
		{
			Queue.Enqueue(new Outgoing
			{
				AbsolutePath = absolutePath,
				RelativePath = relativePath,
				Size = fileInfo.Length
			});
			TotalToSend += fileInfo.Length;
		}
	}

	public static void FinishWhenSent()
	{
		_sendDoneWhenEmpty = true;
	}

	private static void Pump()
	{
		if (!MpSession.Connected)
		{
			return;
		}
		int num = 4;
		while (num-- > 0)
		{
			if (_current == null)
			{
				if (Queue.Count == 0)
				{
					if (_sendDoneWhenEmpty)
					{
						_sendDoneWhenEmpty = false;
						MpSession.Send(MsgId.FilesDone, (NetWriter _) =>
						{
						}, reliable: true, bulk: true);
					}
					break;
				}
				_current = Queue.Dequeue();
				try
				{
					_current.Stream = File.OpenRead(_current.AbsolutePath);
				}
				catch (Exception ex)
				{
					MpLog.Warn("could not open " + _current.RelativePath + ": " + ex.Message);
					_current = null;
					continue;
				}
				_current.Id = ++_nextId;
				Outgoing begin = _current;
				MpSession.Send(MsgId.FileBegin, (NetWriter w) =>
				{
					w.WriteInt(begin.Id);
					w.WriteString(begin.RelativePath);
					w.WriteLong(begin.Size);
				}, reliable: true, bulk: true);
			}
			if (MpSession.PendingReliableBytes() > 786432)
			{
				break;
			}
			long num2 = _current.Size - _current.Sent;
			if (num2 > 0)
			{
				int num3 = (int)Math.Min(196608L, num2);
				byte[] buffer = new byte[num3];
				int read = _current.Stream.Read(buffer, 0, num3);
				if (read <= 0)
				{
					num2 = 0L;
				}
				else
				{
					Outgoing file = _current;
					long offset = file.Sent;
					MpSession.Send(MsgId.FileChunk, (NetWriter w) =>
					{
						w.WriteInt(file.Id);
						w.WriteLong(offset);
						w.WriteBytes(buffer, 0, read);
					}, reliable: true, bulk: true);
					file.Sent += read;
					TotalSent += read;
					num2 = file.Size - file.Sent;
				}
			}
			if (num2 <= 0)
			{
				Outgoing done = _current;
				done.Stream.Dispose();
				MpSession.Send(MsgId.FileEnd, (NetWriter w) =>
				{
					w.WriteInt(done.Id);
				}, reliable: true, bulk: true);
				_current = null;
			}
		}
	}

	private static void OnBegin(NetReader reader)
	{
		int key = reader.ReadInt();
		string text = reader.ReadString();
		long num = reader.ReadLong();
		if (_root == null)
		{
			return;
		}
		string text2 = SafeTarget(_root, text);
		if (text2 == null || num < 0 || !Expected.Remove(text))
		{
			MpLog.Warn("refusing file " + text);
			return;
		}
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(text2) ?? ".");
			string text3 = text2 + ".mpdownload";
			Receiving[key] = new Incoming
			{
				RelativePath = text,
				TempPath = text3,
				FinalPath = text2,
				Stream = File.Create(text3),
				Size = num
			};
			CurrentFile = text;
		}
		catch (Exception ex)
		{
			MpLog.Warn("could not create " + text2 + ": " + ex.Message);
		}
	}

	private static void OnChunk(NetReader reader)
	{
		int key = reader.ReadInt();
		long num = reader.ReadLong();
		byte[] array = reader.ReadBytes();
		if (Receiving.TryGetValue(key, out var value) && num + array.Length <= value.Size)
		{
			value.Stream.Position = num;
			value.Stream.Write(array, 0, array.Length);
			value.Received += array.Length;
			TotalReceived += array.Length;
		}
	}

	private static void OnEnd(NetReader reader)
	{
		int key = reader.ReadInt();
		if (!Receiving.TryGetValue(key, out var value))
		{
			return;
		}
		Receiving.Remove(key);
		value.Stream.Dispose();
		if (value.Received != value.Size)
		{
			Incomplete++;
			MpLog.Warn($"{value.RelativePath} arrived short: {value.Received} of {value.Size} bytes; discarded");
			try
			{
				if (File.Exists(value.TempPath))
				{
					File.Delete(value.TempPath);
				}
				return;
			}
			catch
			{
				return;
			}
		}
		try
		{
			if (File.Exists(value.FinalPath))
			{
				File.Delete(value.FinalPath);
			}
			File.Move(value.TempPath, value.FinalPath);
			FilesReceived++;
			OnFileReceived?.Invoke(value.RelativePath);
		}
		catch (Exception ex)
		{
			MpLog.Warn("could not finish " + value.RelativePath + ": " + ex.Message);
		}
	}

	private static void Reset()
	{
		_current?.Stream?.Dispose();
		_current = null;
		Queue.Clear();
		_sendDoneWhenEmpty = false;
		foreach (Incoming value in Receiving.Values)
		{
			value.Stream?.Dispose();
			try
			{
				if (File.Exists(value.TempPath))
				{
					File.Delete(value.TempPath);
				}
			}
			catch
			{
			}
		}
		Receiving.Clear();
		Expected.Clear();
		_root = null;
		TotalToSend = (TotalSent = (TotalToReceive = (TotalReceived = 0L)));
		Incomplete = 0;
		CurrentFile = "";
		FilesReceived = (FilesExpected = 0);
	}
}
