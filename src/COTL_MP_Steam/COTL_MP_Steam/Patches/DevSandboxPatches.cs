using System;
using System.Collections;
using System.IO;
using System.Reflection;
using HarmonyLib;
using I2.Loc;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

/// <summary>
/// Strictly CLI-gated sandbox isolation helpers for Layer 2 1-PC dual-instance testing.
/// Completely inert when `--mp-save-dir` and `--mp-skip-intro` are absent.
/// Never touches the user's real AppData saves or Steam install.
/// </summary>
[HarmonyPatch]
internal static class DevSandboxPatches
{
	private static string _saveDirOverride;
	private static bool _skipIntro;
	private static bool _parsed;

	[HarmonyPrepare]
	private static bool Prepare() => SkipIntro || !string.IsNullOrWhiteSpace(SaveDirOverride);

	internal static bool HasIsolatedStorage => !string.IsNullOrWhiteSpace(SaveDirOverride)
		&& string.Equals(Application.persistentDataPath, SaveDirOverride, StringComparison.OrdinalIgnoreCase)
		&& string.Equals(Unify.Standalone.UserStorage.basePath, SaveDirOverride, StringComparison.OrdinalIgnoreCase);

	public static string SaveDirOverride
	{
		get
		{
			EnsureParsed();
			return _saveDirOverride;
		}
	}

	public static bool SkipIntro
	{
		get
		{
			EnsureParsed();
			return _skipIntro;
		}
	}

	private static void EnsureParsed()
	{
		if (_parsed) return;
		_parsed = true;
		try
		{
			string[] args = Environment.GetCommandLineArgs();
			for (int i = 0; i < args.Length; i++)
			{
				string a = args[i] ?? string.Empty;
				if (a.StartsWith("--mp-save-dir=", StringComparison.OrdinalIgnoreCase))
					_saveDirOverride = a.Substring("--mp-save-dir=".Length).Trim().Trim('"');
				else if (a.Equals("--mp-save-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
					_saveDirOverride = args[++i].Trim().Trim('"');
				else if (a.Equals("--mp-skip-intro", StringComparison.OrdinalIgnoreCase))
					_skipIntro = true;
			}
		}
		catch
		{
		}
	}

	/// <summary>
	/// Called early in Plugin.Awake() so save paths are redirected before SaveAndLoad initializes.
	/// </summary>
	public static void ApplyEarlySaveRedirect()
	{
		string dir = SaveDirOverride;
		if (string.IsNullOrWhiteSpace(dir))
			return;

		try
		{
			Directory.CreateDirectory(dir);
			Directory.CreateDirectory(Path.Combine(dir, "saves"));
			Directory.CreateDirectory(Path.Combine(dir, "backup"));

			// Redirect Unify.Standalone.UserStorage.basePath
			Unify.Standalone.UserStorage.basePath = dir;

			// Redirect known MMJsonDataReadWriter<T>._persistentPath static caches
			SetJsonReaderPersistentPath(typeof(DataManager), dir);
			SetJsonReaderPersistentPath(typeof(MetaData), dir);
			SetJsonReaderPersistentPath(typeof(SettingsData), dir);
			SetJsonReaderPersistentPath(typeof(src.Managers.PersistenceManager), dir);

			MpLog.Info($"[DevSandbox] redirected save root to {dir}");
		}
		catch (Exception ex)
		{
			MpLog.Warn("[DevSandbox] failed to redirect save dir: " + ex.Message);
		}
	}

	private static void SetJsonReaderPersistentPath(Type dataType, string dir)
	{
		try
		{
			Type closed = typeof(MMJsonDataReadWriter<>).MakeGenericType(dataType);
			FieldInfo field = AccessTools.Field(closed, "_persistentPath");
			field?.SetValue(null, dir);
		}
		catch
		{
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Application), "persistentDataPath", MethodType.Getter)]
	private static bool RedirectPersistentDataPath(ref string __result)
	{
		string dir = SaveDirOverride;
		if (string.IsNullOrWhiteSpace(dir))
			return true;
		__result = dir;
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(LoadMainMenu), "RunSplashScreens")]
	private static bool SkipSplashScreens(ref IEnumerator __result)
	{
		if (!SkipIntro)
			return true;
		__result = FastMainMenu();
		return false;
	}

	private static IEnumerator FastMainMenu()
	{
		yield return new WaitForEndOfFrame();
		try
		{
			LocalizationManager.SetupFonts();
		}
		catch
		{
		}
		MpLog.Info("[DevSandbox] --mp-skip-intro active; jumping straight to Main Menu");
		MMTransition.Play(MMTransition.TransitionType.ChangeSceneAutoResume, MMTransition.Effect.BlackFade, "Main Menu", 0.1f, "", null);
	}
}
