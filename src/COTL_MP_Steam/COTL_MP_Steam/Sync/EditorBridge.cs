using System.Runtime.CompilerServices;
using COTL_MP_Steam.Session;
using CustomSpineLoader.MapEditor.Net;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class EditorBridge
{
	[MethodImpl(MethodImplOptions.NoInlining)]
	public static void Install()
	{
		//IL_000f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0019: Expected Obj, but got Unknown
		EditorNet.Link = (IEditorNetLink)EditorLinkFactory.Build(typeof(IEditorNetLink));
		EditorNet.WhyNotChangeWorld = () => (!MpSession.IsClient || !MpSession.Connected) ? null : "the host decides where the party goes";
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static void Receive(byte channel, byte[] payload)
	{
		EditorNet.Receive(channel, payload);
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static bool PausesTime()
	{
		return EditorNet.PausesTime;
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static bool RemoteOpen()
	{
		return EditorNet.RemoteEditorOpen;
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static string ObjectId(GameObject go)
	{
		return EditorNet.ObjectId(go);
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static float ChromeInsetBottom()
	{
		return EditorNet.ChromeInsetBottom;
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static float ChromeInsetBottomPixels()
	{
		return EditorNet.ChromeInsetBottomPixels;
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static float ChromeInsetTopPixels()
	{
		return EditorNet.ChromeInsetTopPixels;
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static void SessionEnded()
	{
		EditorNet.OnSessionEnded();
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static void SetOverlay(bool typing, bool visible)
	{
		EditorNet.ExternalTyping = typing;
		EditorNet.ExternalOverlayVisible = visible;
	}
}
