// Compile-time reference stub matching exact TypeRef/MemberRef metadata observed in
// COTL_MP_Steam.dll (v0.1.0, REA ev_1eace3d5b5582f38ea4889eab1bbec053d3d953a617f0a92badf02f56f2d7cad).
// Never deployed to the game; at runtime COTL_MP_Steam binds to the real CultTweaker.dll
// only when BepInEx soft-dependency "InfernoDragon0.cotl.CustomSpineLoader" is installed.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace CustomSpineLoader
{
	public static class Plugin
	{
		public static bool TransmogOn(int slot) => throw new NotSupportedException();
	}
}

namespace CustomSpineLoader.Api
{
	public static class CultTweakerApi
	{
		public static IReadOnlyList<int> FollowerLookIds() => throw new NotSupportedException();
		public static string FollowerLook(int followerId) => throw new NotSupportedException();
		public static bool ApplyFollowerLook(int followerId, string look) => throw new NotSupportedException();
		public static void MirrorFollowerLooks(bool on) => throw new NotSupportedException();
		public static void ReloadFollowerWardrobe() => throw new NotSupportedException();
	}
}

namespace CustomSpineLoader.APIHelper
{
	public class CustomDungeon
	{
		public string DungeonName => throw new NotSupportedException();
	}

	public static class CustomDungeonManager
	{
		public static Dictionary<FollowerLocation, CustomDungeon> CustomDungeonList => throw new NotSupportedException();
	}
}

namespace CustomSpineLoader.SpineLoaderHelper
{
	public static class PlayerSpineLoader
	{
		public static List<string> FleeceRotation;
		public static int[] FleeceIndexes;

		public static string ActiveSpineKey(int slot) => throw new NotSupportedException();
		public static int GetFleeceIndex(int slot) => throw new NotSupportedException();
		public static void EnsureLoaded(string spineKey, Action onLoaded, bool force) => throw new NotSupportedException();
		public static bool ApplyFleece(int slot, int index, bool persist) => throw new NotSupportedException();
		public static string SpineNameFromKey(string key) => throw new NotSupportedException();
	}

	public static class FollowerSpineLoader
	{
		public static bool Reload(string skinName) => throw new NotSupportedException();
	}
}

namespace CustomSpineLoader.MapEditor
{
	public static class CTMapDungeon
	{
		public static void RegisterAll() => throw new NotSupportedException();
	}

	public static class DungeonMapPlayback
	{
		public static bool Active => throw new NotSupportedException();
	}

	public class CTLevelBlueprint
	{
		public string LevelName;
	}

	public static class LevelPlayback
	{
		public static bool Active => throw new NotSupportedException();
		public static CTLevelBlueprint CurrentLevel => throw new NotSupportedException();
	}

	public static class HubSession
	{
		public static bool Active => throw new NotSupportedException();
		public static string HubName => throw new NotSupportedException();
	}
}

namespace CustomSpineLoader.MapEditor.Net
{
	public interface IEditorNetLink
	{
	}

	public static class EditorNet
	{
		public static IEditorNetLink Link;
		public static Func<string> WhyNotChangeWorld;
		public static bool ExternalTyping;
		public static bool ExternalOverlayVisible;

		public static bool PausesTime => throw new NotSupportedException();
		public static bool RemoteEditorOpen => throw new NotSupportedException();
		public static float ChromeInsetBottom => throw new NotSupportedException();
		public static float ChromeInsetBottomPixels => throw new NotSupportedException();
		public static float ChromeInsetTopPixels => throw new NotSupportedException();

		public static void Receive(byte channel, byte[] payload) => throw new NotSupportedException();
		public static string ObjectId(GameObject go) => throw new NotSupportedException();
		public static void OnSessionEnded() => throw new NotSupportedException();
	}
}
