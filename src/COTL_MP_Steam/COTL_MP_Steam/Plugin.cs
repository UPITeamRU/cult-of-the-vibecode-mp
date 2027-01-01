using System;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Patches;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.UI;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam;

[BepInPlugin(PluginGuid, PluginName, PluginVer)]
[BepInDependency("io.github.xhayper.COTL_API", BepInDependency.DependencyFlags.HardDependency)]
[BepInDependency("InfernoDragon0.cotl.CustomSpineLoader", BepInDependency.DependencyFlags.SoftDependency)]
public class Plugin : BaseUnityPlugin
{
	public const string PluginGuid = "InfernoDragon0.cotl.COTL_MP_Steam";

	public const string PluginName = "COTL MP Steam";

	public const string PluginVer = "0.2.0";

	internal static ManualLogSource Log;

	internal static Plugin Instance;

	internal static readonly Harmony Harmony = new Harmony("InfernoDragon0.cotl.COTL_MP_Steam");

	internal static string PluginPath;

	internal static ConfigEntry<bool> ContentDownloadEnabled;

	internal static ConfigEntry<bool> ContentIncludeHostSkin;

	internal static ConfigEntry<bool> RequireSameMods;

	internal static ConfigEntry<string> DiscordApplicationId;

	internal static ConfigEntry<string> DiscordLargeImageKey;

	internal static ConfigEntry<bool> DiscordRegisterLaunchHandler;

	internal static ConfigEntry<bool> EditorSyncVerbose;

	internal static ConfigEntry<int> NetworkSendRateKB;

	internal static ConfigEntry<int> FakeRoundTripMs;

	internal static ConfigEntry<float> FakeLossPercent;

	internal static ConfigEntry<float> FakeReorderPercent;

	internal static ConfigEntry<float> FakeDuplicatePercent;

	internal static ConfigEntry<int> FakeRateLimitKB;

	internal static ConfigEntry<KeyboardShortcut> UiPreviewKey;

	internal static ConfigEntry<KeyboardShortcut> OverlayKey;

	internal static ConfigEntry<bool> FlightRecorderEnabled;

	internal static ConfigEntry<bool> GuestCanTriggerDoors;

	internal static ConfigEntry<bool> GuestCanUseBaseMenus;

	internal static ConfigEntry<int> MaxPartySize;

	internal static int PartySize => PartySlots.ClampPartySize(MaxPartySize != null ? MaxPartySize.Value : 4);

	internal static bool Disabled { get; private set; }

	internal static string GameLibsVersion => typeof(Plugin).Assembly.GetCustomAttributes(typeof(AssemblyMetadataAttribute), inherit: false).OfType<AssemblyMetadataAttribute>().FirstOrDefault((AssemblyMetadataAttribute a) => a.Key == "GameLibsVersion")?.Value ?? "";

	private static bool GameVersionSupported()
	{
		if (!Version.TryParse(Application.version, out var result) || !Version.TryParse(GameLibsVersion, out var result2))
		{
			return false;
		}
		return result >= result2;
	}

	private void Awake()
	{
		Log = Logger;
		Instance = this;
		PluginPath = Path.GetDirectoryName(Info.Location);
		DevSandboxPatches.ApplyEarlySaveRedirect();
		if (!GameVersionSupported())
		{
			Disabled = true;
			Log.LogWarning("version not supported, COTL MP Steam will not start.");
			Log.LogInfo("game is " + Application.version + ", this build expects " + GameLibsVersion + " or newer");
			return;
		}
		Lang.Load(PluginPath);
		ContentDownloadEnabled = Config.Bind("ContentDownload", "Enabled", defaultValue: true, "Offer to download the host's CultTweaker content (maps, dungeons, structures, items, skins) when joining. You are always asked before anything is downloaded.");
		ContentIncludeHostSkin = Config.Bind("ContentDownload", "IncludeHostPlayerSkin", defaultValue: true, "When hosting, include the player skin you are wearing in what guests can download. Player skins are large and need a restart on the guest.");
		RequireSameMods = Config.Bind("Handshake", "RequireSameMods", defaultValue: true, "When hosting, refuse guests whose mods are not the same as yours (compared by file hash). Turn off to only log the differences and connect anyway (may cause issues).");
		DiscordApplicationId = Config.Bind("Discord", "ApplicationId", "1544657093045256274", "Discord Application ID used for Rich Presence. Empty disables Discord presence.");
		DiscordLargeImageKey = Config.Bind("Discord", "LargeImageKey", "", "Optional Rich Presence art asset key from the same Discord application, shown as the large icon. Empty shows no icon.");
		DiscordRegisterLaunchHandler = Config.Bind("Discord", "RegisterLaunchHandler", defaultValue: true, "Register a discord-<ApplicationId> URL handler so Discord can start the game through Steam when you accept an invite while the game is closed.");
		EditorSyncVerbose = Config.Bind("EditorSync", "Verbose", defaultValue: false, "Log every CultTweaker map editor message sent and received (channel, size, reliability), every blob fragment and every shipped file. Pair with CultTweaker's MapEditor / NetVerbose when reporting an editor sync problem.");
		NetworkSendRateKB = Config.Bind("Network", "SendRateKB", 2048, "Send rate of the session connection in KB per second, shared by gameplay and content downloads. Must be between 128 to 16384.");
		FakeRoundTripMs = Config.Bind("NetworkDebug", "FakeRoundTripMs", 0, "Testing only. Adds this many milliseconds to the round trip, using Steam's own packet simulation on this machine. Set it on the guest to play as a guest on a slow link. Applied when a session starts; 0 is off.");
		FakeLossPercent = Config.Bind("NetworkDebug", "FakeLossPercent", 0f, "Testing only. Drops this percentage (0 to 100) of the packets this machine sends and of those it receives. Applied when a session starts; 0 is off.");
		FakeReorderPercent = Config.Bind("NetworkDebug", "FakeReorderPercent", 0f, "Testing only. Holds back this percentage (0 to 100) of packets in each direction by 50 ms so they arrive out of order. Applied when a session starts; 0 is off.");
		FakeDuplicatePercent = Config.Bind("NetworkDebug", "FakeDuplicatePercent", 0f, "Testing only. Sends this percentage (0 to 100) of packets in each direction twice, the copy up to 50 ms late. Applied when a session starts; 0 is off.");
		FakeRateLimitKB = Config.Bind("NetworkDebug", "FakeRateLimitKB", 0, "Testing only. Caps this machine's link at this many KB per second in each direction, below Network.SendRateKB to see what a weak connection does. Applied when a session starts; 0 is off.");
		UiPreviewKey = Config.Bind("Debug", "UiPreviewKey", new KeyboardShortcut(KeyCode.F9, KeyCode.LeftControl), "Testing only. Outside a session, each press steps through the join panel states, the players overlay and the multiplayer hub with sample data and shows a sample badge, toasts and chat lines; the last press hides them. Clear it to turn the preview off.");
		OverlayKey = Config.Bind("Interface", "PlayersOverlayHoldKey", new KeyboardShortcut(KeyCode.BackQuote), "Hold this key during a session to see who is here and how each link feels. Clear it to turn the overlay off; it still shows by itself while someone downloads from the host.");
		FlightRecorderEnabled = Config.Bind("Diagnostics", "FlightRecorder", defaultValue: false, "Record 10 Hz + event JSONL flight traces for host-vs-guest desync analysis. Off by default.");
		GuestCanTriggerDoors = Config.Bind("Gameplay", "GuestCanTriggerDoors", defaultValue: true, "Allow the guest to trigger cleared dungeon doors and base/Church transitions by requesting them from the host.");
		GuestCanUseBaseMenus = Config.Bind("Gameplay", "GuestCanUseBaseMenus", defaultValue: true, "Allow the guest to use supported base building menus, farming plots, and shops with host reconciliation.");
		MaxPartySize = Config.Bind("Multiplayer", "MaxPlayers", defaultValue: 4, "How many players may be in one session, host included: 2 (classic), 3 or 4. The host's value applies to the session; guests need the same protocol build.");
		Features.Bind(Config);
		try
		{
			typeof(Plugin).Assembly.GetTypes();
			Log.LogInfo("[MP] every type in this mod loads");
		}
		catch (ReflectionTypeLoadException ex)
		{
			string text = ((ex.LoaderExceptions == null || ex.LoaderExceptions.Length == 0) ? "unknown" : ex.LoaderExceptions[0]?.Message);
			Log.LogWarning("[MP] some types in this mod fail to load (" + text + "); other mods that scan every assembly, like the game's text effects, will break");
		}
		GameObject gameObject = new GameObject("COTL MP Steam");
		gameObject.AddComponent<NetRunner>();
		gameObject.AddComponent<PreReleaseBanner>();
	}

	private void OnEnable()
	{
		if (!Disabled)
		{
			Harmony.PatchAll();
			Logger.LogInfo("Loaded COTL MP Steam!");
		}
	}

	private void OnDisable()
	{
		if (!Disabled)
		{
			Harmony.UnpatchSelf();
			Logger.LogInfo("Unloaded COTL MP Steam!");
		}
	}
}
