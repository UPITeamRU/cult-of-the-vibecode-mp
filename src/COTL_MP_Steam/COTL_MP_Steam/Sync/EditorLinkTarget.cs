using System.Collections.Generic;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.UI;

namespace COTL_MP_Steam.Sync;

public static class EditorLinkTarget
{
	public static bool Connected()
	{
		return MpSession.Connected;
	}

	public static bool IsHost()
	{
		return MpSession.IsHost;
	}

	public static string PeerName()
	{
		return MpSession.PeerName;
	}

	public static void Send(byte channel, byte[] payload, bool reliable)
	{
		EditorSync.Enqueue(channel, payload, reliable);
	}

	public static void Notice(string text)
	{
		Toasts.Show(Tone.Info, "i", text);
	}

	public static void ShipFiles(IReadOnlyList<string> relativePaths)
	{
		EditorSync.Ship(relativePaths);
	}
}
