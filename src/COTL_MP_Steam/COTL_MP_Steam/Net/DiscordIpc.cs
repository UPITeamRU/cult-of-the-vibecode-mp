using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace COTL_MP_Steam.Net;

internal sealed class DiscordIpc
{
	private const int OpHandshake = 0;

	private const int OpFrame = 1;

	private const int OpClose = 2;

	private const int OpPing = 3;

	private const int OpPong = 4;

	private const int RetryMs = 15000;

	private const int PollMs = 100;

	private const int ReadyTimeoutMs = 3000;

	private const int MaxPipes = 10;

	private const int MaxFrameBytes = 1048576;

	private readonly string _applicationId;

	private readonly int _pid = Process.GetCurrentProcess().Id;

	private readonly object _gate = new object();

	private readonly AutoResetEvent _wake = new AutoResetEvent(initialState: false);

	private readonly ConcurrentQueue<string> _logs = new ConcurrentQueue<string>();

	private readonly ConcurrentQueue<Action> _mainThreadEvents = new ConcurrentQueue<Action>();

	private readonly ConcurrentQueue<JObject> _commands = new ConcurrentQueue<JObject>();

	private readonly Thread _worker;

	private NamedPipeClientStream _pipe;

	private JObject _wanted;

	private JObject _sent;

	private volatile bool _stop;

	private bool _ready;

	private int _nonce;

	private bool _loggedMissing;

	public event Action<string> OnJoin;

	public event Action<string, string> OnJoinRequest;

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool PeekNamedPipe(IntPtr handle, IntPtr buffer, uint bufferSize, IntPtr bytesRead, out uint available, IntPtr bytesLeft);

	public DiscordIpc(string applicationId)
	{
		_applicationId = applicationId;
		_worker = new Thread(Run)
		{
			IsBackground = true,
			Name = "COTL MP Steam Discord"
		};
		_worker.Start();
	}

	public void SetActivity(JObject activity)
	{
		lock (_gate)
		{
			_wanted = activity;
		}
		_wake.Set();
	}

	public void Respond(string userId, bool accept)
	{
		_commands.Enqueue(Command(accept ? "SEND_ACTIVITY_JOIN_INVITE" : "CLOSE_ACTIVITY_REQUEST", new JObject { ["user_id"] = userId }));
		_wake.Set();
	}

	public void Tick()
	{
		string result;
		while (_logs.TryDequeue(out result))
		{
			MpLog.Info(result);
		}
		Action result2;
		while (_mainThreadEvents.TryDequeue(out result2))
		{
			result2();
		}
	}

	public void Close()
	{
		_stop = true;
		_wake.Set();
		_worker.Join(1500);
		Tick();
	}

	private void Run()
	{
		while (!_stop)
		{
			if (_pipe == null && !TryConnect())
			{
				_wake.WaitOne(15000);
				continue;
			}
			PumpIncoming();
			if (_pipe != null)
			{
				FlushOutgoing();
				_wake.WaitOne(100);
			}
		}
		if (_pipe != null)
		{
			if (_sent != null)
			{
				Write(1, ActivityCommand(null));
			}
			Write(2, new JObject());
			Drop("closing");
		}
	}

	private bool TryConnect()
	{
		for (int i = 0; i < 10; i++)
		{
			NamedPipeClientStream namedPipeClientStream = null;
			try
			{
				namedPipeClientStream = new NamedPipeClientStream(".", "discord-ipc-" + i, PipeDirection.InOut, PipeOptions.None);
				namedPipeClientStream.Connect(0);
			}
			catch (Exception)
			{
				namedPipeClientStream?.Dispose();
				continue;
			}
			_pipe = namedPipeClientStream;
			_sent = null;
			_ready = false;
			if (!Write(0, new JObject
			{
				["v"] = 1,
				["client_id"] = _applicationId
			}))
			{
				return false;
			}
			int num = Environment.TickCount + 3000;
			while (!_ready && _pipe != null && Environment.TickCount < num)
			{
				PumpIncoming();
				if (!_ready)
				{
					Thread.Sleep(20);
				}
			}
			if (_pipe == null)
			{
				return false;
			}
			if (!_ready)
			{
				Drop("no READY from Discord");
				return false;
			}
			Write(1, Subscribe("ACTIVITY_JOIN"));
			Write(1, Subscribe("ACTIVITY_JOIN_REQUEST"));
			_loggedMissing = false;
			_logs.Enqueue("Discord presence connected on pipe " + i);
			return _pipe != null;
		}
		if (!_loggedMissing)
		{
			_loggedMissing = true;
			_logs.Enqueue("Discord is not running; presence will retry in the background");
		}
		return false;
	}

	private void FlushOutgoing()
	{
		JObject wanted;
		lock (_gate)
		{
			wanted = _wanted;
		}
		if (!JToken.DeepEquals(wanted, _sent) && Write(1, ActivityCommand(wanted)))
		{
			_sent = wanted;
		}
		JObject result;
		while (_pipe != null && _commands.TryDequeue(out result))
		{
			Write(1, result);
		}
	}

	private void PumpIncoming()
	{
		while (_pipe != null && Available() >= 8)
		{
			string text = ReadFrame(out var opcode);
			if (text == null)
			{
				break;
			}
			Handle(opcode, text);
		}
	}

	private int Available()
	{
		try
		{
			if (!PeekNamedPipe(_pipe.SafePipeHandle.DangerousGetHandle(), IntPtr.Zero, 0u, IntPtr.Zero, out var available, IntPtr.Zero))
			{
				Drop("pipe closed (peek error " + Marshal.GetLastWin32Error() + ")");
				return 0;
			}
			return (int)available;
		}
		catch (Exception ex)
		{
			Drop("peek failed: " + ex.Message);
			return 0;
		}
	}

	private void Handle(int opcode, string text)
	{
		switch (opcode)
		{
		case 2:
			Drop("Discord closed the connection: " + text);
			return;
		case 3:
			Write(4, SafeParse(text) ?? new JObject());
			return;
		case 4:
			return;
		}
		JObject jObject = SafeParse(text);
		if (jObject == null)
		{
			return;
		}
		switch (jObject["evt"]?.ToString())
		{
		case "READY":
			_ready = true;
			break;
		case "ERROR":
			_logs.Enqueue("Discord presence error: " + (jObject["data"]?["message"]?.ToString() ?? text));
			break;
		case "ACTIVITY_JOIN":
		{
			string secret = jObject["data"]?["secret"]?.ToString() ?? "";
			_mainThreadEvents.Enqueue(() =>
			{
				OnJoin?.Invoke(secret);
			});
			_wake.Set();
			break;
		}
		case "ACTIVITY_JOIN_REQUEST":
		{
			JToken jToken = jObject["data"]?["user"];
			string id = jToken?["id"]?.ToString() ?? "";
			string name = jToken?["global_name"]?.ToString();
			if (string.IsNullOrEmpty(name))
			{
				name = jToken?["username"]?.ToString() ?? "a Discord user";
			}
			_mainThreadEvents.Enqueue(() =>
			{
				OnJoinRequest?.Invoke(id, name);
			});
			break;
		}
		}
	}

	private static JObject SafeParse(string text)
	{
		try
		{
			return JObject.Parse(text);
		}
		catch (Exception)
		{
			return null;
		}
	}

	private bool Write(int opcode, JObject payload)
	{
		if (_pipe == null)
		{
			return false;
		}
		try
		{
			byte[] bytes = Encoding.UTF8.GetBytes(payload.ToString(Formatting.None));
			byte[] array = new byte[8 + bytes.Length];
			BitConverter.GetBytes(opcode).CopyTo(array, 0);
			BitConverter.GetBytes(bytes.Length).CopyTo(array, 4);
			bytes.CopyTo(array, 8);
			_pipe.Write(array, 0, array.Length);
			_pipe.Flush();
			return true;
		}
		catch (Exception ex)
		{
			Drop("write failed: " + ex.Message);
			return false;
		}
	}

	private string ReadFrame(out int opcode)
	{
		opcode = -1;
		try
		{
			byte[] array = new byte[8];
			if (!ReadExact(_pipe, array, 8))
			{
				throw new IOException("pipe closed");
			}
			opcode = BitConverter.ToInt32(array, 0);
			int num = BitConverter.ToInt32(array, 4);
			if (num < 0 || num > 1048576)
			{
				throw new IOException("bad frame length " + num);
			}
			byte[] array2 = new byte[num];
			if (!ReadExact(_pipe, array2, num))
			{
				throw new IOException("pipe closed");
			}
			return Encoding.UTF8.GetString(array2);
		}
		catch (Exception ex)
		{
			Drop("read failed: " + ex.Message);
			return null;
		}
	}

	private static bool ReadExact(Stream stream, byte[] buffer, int count)
	{
		int num;
		for (int i = 0; i < count; i += num)
		{
			num = stream.Read(buffer, i, count - i);
			if (num <= 0)
			{
				return false;
			}
		}
		return true;
	}

	private void Drop(string why)
	{
		NamedPipeClientStream pipe = _pipe;
		_pipe = null;
		_sent = null;
		_ready = false;
		if (pipe != null)
		{
			try
			{
				pipe.Dispose();
			}
			catch (Exception)
			{
			}
			_logs.Enqueue("Discord presence disconnected: " + why);
		}
	}

	private JObject ActivityCommand(JObject activity)
	{
		JObject jObject = new JObject { ["pid"] = _pid };
		if (activity != null)
		{
			jObject["activity"] = activity;
		}
		return Command("SET_ACTIVITY", jObject);
	}

	private JObject Subscribe(string evt)
	{
		JObject jObject = Command("SUBSCRIBE", new JObject());
		jObject["evt"] = evt;
		return jObject;
	}

	private JObject Command(string cmd, JObject args)
	{
		return new JObject
		{
			["cmd"] = cmd,
			["args"] = args,
			["nonce"] = Interlocked.Increment(ref _nonce).ToString()
		};
	}
}
