using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using COTL_MP_Steam.Sync;
using COTL_MP_Steam.Patches;
using Lamb.UI;
using Lamb.UI.MainMenu;
using MMBiomeGeneration;
using MMRoomGeneration;
using MMTools;
using Newtonsoft.Json;
using UnityEngine;

namespace COTL_MP_Steam.Session;

/// <summary>
/// Dev-only newline-delimited JSON RPC bridge bound strictly to 127.0.0.1 (--mp-bridge-port=N).
/// Completely disabled when the flag is absent. Executes all Unity/game actions on the main thread
/// from NetRunner.Update().
/// </summary>
internal static class DevBridge
{
	private sealed class PendingCommand
	{
		public string Line;
		public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
		public string Response;
	}

	private static int _port;
	private static TcpListener _listener;
	private static Thread _acceptThread;
	private static volatile bool _running;
	private static readonly ConcurrentQueue<PendingCommand> Queue = new ConcurrentQueue<PendingCommand>();

	static DevBridge()
	{
		ParseCommandLine();
	}

	private static void ParseCommandLine()
	{
		try
		{
			string[] args = Environment.GetCommandLineArgs();
			for (int i = 0; i < args.Length; i++)
			{
				string a = args[i] ?? string.Empty;
				if (a.StartsWith("--mp-bridge-port=", StringComparison.OrdinalIgnoreCase))
					int.TryParse(a.Substring("--mp-bridge-port=".Length).Trim(), out _port);
				else if (a.Equals("--mp-bridge-port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
					int.TryParse(args[++i].Trim(), out _port);
			}
		}
		catch
		{
		}
	}

	public static bool Enabled => _port > 0 && _port <= 65535;
	internal static bool ScriptedInput { get; private set; }

	public static void Start()
	{
		if (!Enabled || _running)
			return;
		try
		{
			bool isolated = MpSession.IsLocalLoopback && DevSandboxPatches.HasIsolatedStorage;
			var args = Environment.GetCommandLineArgs();
			ScriptedInput = isolated && Array.IndexOf(args, "--mp-scripted-input") >= 0;
			if (isolated && Array.IndexOf(args, "--mp-small-sandbox") >= 0)
			{
				// Limit resource use when several Unity instances share one PC.
				QualitySettings.globalTextureMipmapLimit = 1;
				QualitySettings.vSyncCount = 0;
				Application.targetFrameRate = 40;
				MpLog.Info("[DevBridge] reduced texture resolution for the multi-client sandbox");
			}
			_listener = new TcpListener(IPAddress.Loopback, _port);
			_listener.Start();
			_running = true;
			_acceptThread = new Thread(AcceptLoop)
			{
				IsBackground = true,
				Name = "COTL_MP_DevBridge"
			};
			_acceptThread.Start();
			MpLog.Info($"[DevBridge] listening on 127.0.0.1:{_port}");
		}
		catch (Exception ex)
		{
			ScriptedInput = false;
			MpLog.Warn($"[DevBridge] failed to bind 127.0.0.1:{_port}: {ex.Message}");
			_running = false;
		}
	}

	public static void Shutdown()
	{
		_running = ScriptedInput = false;
		try { _listener?.Stop(); } catch { }
		_listener = null;
	}

	private static void AcceptLoop()
	{
		while (_running && _listener != null)
		{
			TcpClient client;
			try
			{
				client = _listener.AcceptTcpClient();
			}
			catch
			{
				break;
			}
			ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
		}
	}

	private static void HandleClient(TcpClient client)
	{
		using (client)
		{
			try
			{
				client.ReceiveTimeout = 5000;
				client.SendTimeout = 5000;
				using NetworkStream stream = client.GetStream();
				using var reader = new StreamReader(stream, Encoding.UTF8);
				using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };

				string line;
				while (_running && (line = reader.ReadLine()) != null)
				{
					if (string.IsNullOrWhiteSpace(line))
						continue;
					var cmd = new PendingCommand { Line = line.Trim() };
					Queue.Enqueue(cmd);
					if (cmd.Done.Wait(5000))
					{
						writer.WriteLine(cmd.Response ?? "{\"ok\":false,\"error\":\"empty\"}");
					}
					else
					{
						writer.WriteLine("{\"ok\":false,\"error\":\"main_thread_timeout\"}");
					}
				}
			}
			catch
			{
			}
		}
	}

	public static void Update()
	{
		if (!_running)
			return;
		int budget = 16;
		while (budget-- > 0 && Queue.TryDequeue(out PendingCommand cmd))
		{
			try
			{
				cmd.Response = ExecuteOnMainThread(cmd.Line);
			}
			catch (Exception ex)
			{
				cmd.Response = JsonConvert.SerializeObject(new { ok = false, error = ex.Message });
			}
			finally
			{
				cmd.Done.Set();
			}
		}
	}

	private static string ExecuteOnMainThread(string line)
	{
		string[] parts = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
		if (parts.Length == 0)
			return "{\"ok\":false,\"error\":\"empty_command\"}";

		string verb = parts[0].ToUpperInvariant();
		switch (verb)
		{
			case "GET_STATE":
				return FlightRecorder.BuildStateJson();

			case "PENTAGRAM_OPEN":
			case "PENTAGRAM_CANCEL":
			case "PENTAGRAM_HIDE":
			{
				if (!MpSession.IsLocalLoopback || !DevSandboxPatches.HasIsolatedStorage || !MpSession.Connected ||
					!DataManager.Instance.DisableSaving || PlayerFarming.Location != FollowerLocation.Base ||
					MMTransition.IsPlaying || Slots.Local?.state == null)
					return "{\"ok\":false,\"error\":\"isolated_base_required\"}";
				if (verb == "PENTAGRAM_OPEN")
				{
					var portal = Interaction_BaseTeleporter.Instance;
					if (portal == null || !portal.isActiveAndEnabled || Slots.Local.state.CURRENT_STATE != StateMachine.State.Idle)
						return "{\"ok\":false,\"error\":\"teleporter_not_ready\"}";
					portal.OnInteract(Slots.Local.state);
					return "{\"ok\":true}";
				}
				var map = UnityEngine.Object.FindObjectOfType<UIWorldMapMenuController>();
				if (map == null || map.IsHiding) return "{\"ok\":false,\"error\":\"map_not_open\"}";
				if (verb == "PENTAGRAM_CANCEL") map.OnCancelButtonInput();
				else map.Hide(immediate: true);
				return "{\"ok\":true}";
			}

			case "HOST_LOCAL":
				if (!MpSession.IsLocalLoopback || !Slots.InPlayableScene || !MpSession.HostAtBase)
					return "{\"ok\":false,\"error\":\"host_not_at_base\"}";
				MpSession.Host();
				return JsonConvert.SerializeObject(new { ok = MpSession.IsHost, state = MpSession.State.ToString(), role = MpSession.Role.ToString() });

			case "JOIN_LOCAL":
				MpSession.JoinLocal();
				return JsonConvert.SerializeObject(new { ok = MpSession.IsClient && MpSession.IsLocalLoopback, state = MpSession.State.ToString(), role = MpSession.Role.ToString() });

			case "NEW_BASE":
			case "LOAD_SAVE":
			{
				if (!MpSession.IsLocalLoopback || !DevSandboxPatches.HasIsolatedStorage || MpSession.Active)
					return "{\"ok\":false,\"error\":\"isolated_sandbox_required\"}";
				int slot = 0;
				if (parts.Length > 1 && (!int.TryParse(parts[1], out slot) || slot < 0 || slot > 9))
					return "{\"ok\":false,\"error\":\"invalid_slot\"}";
				var menu = UnityEngine.Object.FindObjectOfType<LoadMenu>(includeInactive: true);
				if (menu == null || MMTransition.IsPlaying)
					return "{\"ok\":false,\"error\":\"menu_not_ready\"}";
				if (verb == "LOAD_SAVE")
				{
					if (!SaveAndLoad.SaveExist(slot))
						return "{\"ok\":false,\"error\":\"missing_save\"}";
					menu.OnTryLoadSaveSlot(slot);
				}
				else
				{
					SaveAndLoad.SAVE_SLOT = slot;
					menu.BeginNewGame(new UINewGameOptionsMenuController.NewGameOptions
					{
						QuickStart = true,
						DifficultyIndex = DifficultyManager.AllAvailableDifficulties().IndexOf(DifficultyManager.Difficulty.Medium)
					});
					DataManager.Instance.DisableSaving = true;
					// Give the disposable test world its first crusade door before the
					// base loads. Never change the progression of a supplied save.
					if (parts.Length > 2 && parts[2] == "Dungeon1")
					{
						DataManager.Instance.IntroDoor1 = true;
						if (!DataManager.Instance.UnlockedDungeonDoor.Contains(FollowerLocation.Dungeon1_1))
							DataManager.Instance.UnlockedDungeonDoor.Add(FollowerLocation.Dungeon1_1);
					}
				}
				return JsonConvert.SerializeObject(new { ok = true, slot });
			}

			case "DUNGEON_PROBE":
			{
				if (!MpSession.IsLocalLoopback || !DevSandboxPatches.HasIsolatedStorage || !MpSession.Connected ||
					!LocationManager.IsDungeonActive() || !DataManager.Instance.DisableSaving)
					return "{\"ok\":false,\"error\":\"requires_disposable_dungeon\"}";
				Slots.Local.health.GodMode = Health.CheatMode.God;
				Slots.Remote.health.GodMode = Health.CheatMode.God;
				var models = new System.Collections.Generic.List<object>();
				foreach (var enemy in Health.team2)
				{
					if (enemy == null || !enemy.gameObject.activeInHierarchy)
						continue;
					var spine = enemy.GetComponentInChildren<Spine.Unity.SkeletonAnimation>(true);
					models.Add(new { enemy.name, spine = spine?.name, active = spine?.gameObject.activeInHierarchy,
						updates = spine?.enabled, alpha = spine?.skeleton?.A, scale = spine?.transform.lossyScale.ToString(),
						renderer = spine?.GetComponent<MeshRenderer>()?.enabled });
				}
				return JsonConvert.SerializeObject(new { ok = true, models });
			}
			case "HIDE_GUEST_BODY":
			case "RECYCLE_GUEST_ENEMY":
			{
				if (!MpSession.IsLocalLoopback || !DevSandboxPatches.HasIsolatedStorage || !MpSession.IsClient ||
					!MpSession.Connected || !LocationManager.IsDungeonActive() || !DataManager.Instance.DisableSaving)
					return "{\"ok\":false,\"error\":\"requires_disposable_dungeon\"}";
				int id = EnemySync.SimulateGuestBodyLoss(verb == "RECYCLE_GUEST_ENEMY");
				return JsonConvert.SerializeObject(new { ok = id > 0, id, visible = EnemySync.VisibleBodies() });
			}

			case "SNOW_SETUP":
			case "SNOW_OFFER":
			case "SNOW_ADVANCE":
			case "SNOW_PROBE":
			case "COOP_STATUE":
			case "COOP_COLLECT":
			case "COOP_WALK":
			case "COOP_SHORE":
			case "COOP_FISH":
			case "COOP_REEL_HOLD":
			case "COOP_PROBE":
				if (!MpSession.IsLocalLoopback || !DevSandboxPatches.HasIsolatedStorage || !MpSession.Connected ||
					!ScriptedInput || DataManager.Instance == null || !DataManager.Instance.DisableSaving || Slots.Remote == null)
					return "{\"ok\":false,\"error\":\"requires_disposable_world\"}";
				return GameplayProbe.Run(verb);

			case "BASE_FIXTURE":
			case "BASE_TAKE":
			case "BASE_STATUS":
			case "BASE_BLESS":
			case "BASE_ROMANCE":
			{
				if (!MpSession.IsLocalLoopback || !DevSandboxPatches.HasIsolatedStorage || !MpSession.Connected ||
					PlayerFarming.Location != FollowerLocation.Base || !DataManager.Instance.DisableSaving || Slots.Remote == null)
					return "{\"ok\":false,\"error\":\"requires_disposable_world\"}";
				if (verb == "BASE_FIXTURE" && MpSession.IsHost)
				{
					Vector3 spot = Slots.Remote.transform.position + Vector3.up;
					var data = StructuresData.GetInfoByType(StructureBrain.TYPES.LUMBERJACK_STATION, 0);
					data.IgnoreGrid = true;
					for (int index = 0; index < 7; index++)
						data.Inventory.Add(new InventoryItem(InventoryItem.ITEM_TYPE.LOG, 1));
					StructureManager.BuildStructure(FollowerLocation.Base, data, spot, Vector2Int.one, animateIn: false);
					var npc = FollowerManager.CreateNewFollower(FollowerLocation.Base, spot + Vector3.right);
					return JsonConvert.SerializeObject(new { ok = true, id = data.ID, follower = npc.Brain.Info.ID,
						logs = Inventory.GetItemQuantity(InventoryItem.ITEM_TYPE.LOG) });
				}
				if (parts.Length < 3 || !int.TryParse(parts[1], out int id) || !int.TryParse(parts[2], out int followerId))
					return "{\"ok\":false,\"error\":\"missing_fixture_ids\"}";
				var chest = LumberjackStation.LumberjackStations.Find(c => c != null && c.Structure?.Structure_Info?.ID == id);
				var follower = FollowerManager.FindFollowerByID(followerId);
				if (verb == "BASE_TAKE" && MpSession.IsClient && chest != null)
				{
					chest.OnInteract(Slots.Local.state);
					chest.OnInteract(Slots.Local.state);
				}
				if (verb == "BASE_BLESS" && MpSession.IsClient && follower != null)
					FollowerCommandSync.LocalFinalized(follower.Interaction_FollowerInteraction, new[] { FollowerCommands.Bless });
				if (verb == "BASE_ROMANCE" && MpSession.IsClient && follower != null)
					FollowerCommandSync.LocalFinalized(follower.Interaction_FollowerInteraction, new[] { FollowerCommands.Romance });
				int weeds = 0;
				foreach (var weed in WeedManager.WeedManagers)
					if (weed != null && weed.ChosenWeed != null && !weed.SelfInitialise)
						weeds++;
				Vector3 pos = follower != null ? follower.transform.position : Vector3.zero;
				return JsonConvert.SerializeObject(new { ok = true, weeds, stacks = chest?.StructureInfo?.Inventory?.Count ?? -1,
					logs = Inventory.GetItemQuantity(InventoryItem.ITEM_TYPE.LOG), npc = follower != null,
					blessed = follower?.Brain?.Stats?.ReceivedBlessing == true, kisses = follower?.Brain?._directInfoAccess?.SmoochCount,
					pos = new[] { pos.x, pos.y },
					wheel = follower != null && follower.Interaction_FollowerInteraction?.followerInteractionWheelInstance != null });
			}

			case "CULT_PROBE":
			{
				if (!MpSession.IsLocalLoopback || !DevSandboxPatches.HasIsolatedStorage || !MpSession.Connected ||
					PlayerFarming.Location != FollowerLocation.Base || !DataManager.Instance.DisableSaving)
					return "{\"ok\":false,\"error\":\"requires_disposable_world\"}";
				if (MpSession.IsHost)
				{
					DataManager.Instance.AbilityPoints = 2;
					DataManager.Instance.CompletedDoctrineStones = 1;
					DataManager.Instance.DoctrineCurrentCount = 2;
					return "{\"ok\":true}";
				}
				foreach (var upgrade in GameManager.GetInstance().UpgradeTreeConfiguration.AllUpgrades)
				{
					if (!CultSync.CanBuy(upgrade)) continue;
					CultSync.ProbeDuplicateUpgrade(upgrade);
					return JsonConvert.SerializeObject(new { ok = true, upgrade = upgrade.ToString() });
				}
				return "{\"ok\":false,\"error\":\"no_available_upgrade\"}";
			}

			case "RETURN_BASE":
				if (!MpSession.IsLocalLoopback || !DevSandboxPatches.HasIsolatedStorage || !MpSession.IsHost ||
					!MpSession.Connected || !DataManager.Instance.DisableSaving || !LocationManager.IsDungeonActive())
					return "{\"ok\":false,\"error\":\"requires_disposable_dungeon\"}";
				GameManager.ToShip();
				return "{\"ok\":true}";

			case "MOVE_TO":
			{
				if (parts.Length < 3 ||
					!float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
					!float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float y))
					return "{\"ok\":false,\"error\":\"usage: MOVE_TO x y\"}";

				PlayerFarming local = Slots.Local;
				if (local == null)
					return "{\"ok\":false,\"error\":\"no_local_player\"}";

				Vector3 target = new Vector3(x, y, local.transform.position.z);
				local.GoToAndStop(target, null, IdleOnEnd: true, DisableCollider: false, null, 5f, forcePositionOnTimeout: true);
				return JsonConvert.SerializeObject(new { ok = true, target = new[] { x, y } });
			}

			case "USE_DOOR":
			{
				if (parts.Length < 2)
					return "{\"ok\":false,\"error\":\"usage: USE_DOOR dir|dest\"}";
				string arg = parts[1];
				PlayerFarming local = Slots.Local;
				if (local == null)
					return "{\"ok\":false,\"error\":\"no_local_player\"}";

				if (arg.Equals("Dungeon1", StringComparison.OrdinalIgnoreCase) || arg.Equals("NextRoom", StringComparison.OrdinalIgnoreCase))
				{
					if (!MpSession.IsLocalLoopback || !DevSandboxPatches.HasIsolatedStorage || !MpSession.IsHost)
						return "{\"ok\":false,\"error\":\"isolated_host_required\"}";
					var collider = local.GetComponent<Collider2D>();
					if (collider == null)
						return "{\"ok\":false,\"error\":\"no_player_collider\"}";
					if (arg.Equals("Dungeon1", StringComparison.OrdinalIgnoreCase))
					{
						foreach (var door in UnityEngine.Object.FindObjectsOfType<Interaction_BaseDungeonDoor>())
						{
							if (door.Location != FollowerLocation.Dungeon1_1 || door.Used || !door.Unlocked)
								continue;
							door.OnTriggerEnter2D(collider);
							return JsonConvert.SerializeObject(new { ok = door.Used, door = door.SceneName });
						}
						return "{\"ok\":false,\"error\":\"dungeon_door_unavailable\"}";
					}
					foreach (Door door in Door.Doors)
					{
						if (door == null || !door.isActiveAndEnabled || door.Used)
							continue;
						if (door.ConnectionType != GenerateRoom.ConnectionTypes.True &&
							door.ConnectionType != GenerateRoom.ConnectionTypes.DungeonFirstRoom &&
							door.ConnectionType != GenerateRoom.ConnectionTypes.Tarot)
							continue;
						door.OnTriggerEnter2D(collider);
						return JsonConvert.SerializeObject(new { ok = door.Used, door = door.direction.ToString() });
					}
					return "{\"ok\":false,\"error\":\"no_connected_room\"}";
				}

				if (Enum.TryParse<FollowerLocation>(arg, true, out FollowerLocation dest))
				{
					EnterBuilding[] doors = UnityEngine.Object.FindObjectsOfType<EnterBuilding>();
					foreach (EnterBuilding eb in doors)
					{
						if (eb != null && eb.isActiveAndEnabled && eb.Destination == dest)
						{
							Collider2D c = local.GetComponent<Collider2D>();
							if (c == null)
								return "{\"ok\":false,\"error\":\"no_player_collider\"}";
							eb.OnTriggerEnter2D(c);
							return JsonConvert.SerializeObject(new { ok = true, door = dest.ToString() });
						}
					}
					return JsonConvert.SerializeObject(new { ok = false, error = "enter_building_not_found", dest = dest.ToString() });
				}

				if (BiomeGenerator.Instance != null)
				{
					Vector2Int dirVec = arg.ToUpperInvariant() switch
					{
						"N" or "NORTH" => Vector2Int.up,
						"S" or "SOUTH" => Vector2Int.down,
						"E" or "EAST" => Vector2Int.right,
						"W" or "WEST" => Vector2Int.left,
						_ => Vector2Int.zero
					};
					if (dirVec != Vector2Int.zero)
					{
						BiomeGenerator.ChangeRoom(dirVec);
						return JsonConvert.SerializeObject(new { ok = true, dir = arg });
					}
				}
				return "{\"ok\":false,\"error\":\"unknown_door_target\"}";
			}

			case "KNOCKOUT_GUEST":
			case "REVIVE_GUEST":
			{
				if (!MpSession.IsLocalLoopback || !DevSandboxPatches.HasIsolatedStorage ||
					!MpSession.IsHost || !MpSession.Connected || Slots.Local == null || Slots.Remote == null)
					return "{\"ok\":false,\"error\":\"isolated_host_required\"}";
				var goat = Slots.Remote;
				if (verb == "KNOCKOUT_GUEST")
				{
					if (goat.IsKnockedOut || goat.health.CurrentHP != goat.health.HP)
						return "{\"ok\":false,\"error\":\"requires_living_red_hearts_only\"}";
					// Ask the harness to wait for a full window between vanilla auto-revives.
					if (RoomLockController.DoorsOpen && Time.time - CoopManager.Instance.AutoReviveBuffer > 1.5f)
						return JsonConvert.SerializeObject(new { ok = true, knockedOut = false });
					goat.health.HP = 0f;
					CoopManager.KnockOutPlayer(goat);
					return JsonConvert.SerializeObject(new { ok = goat.IsKnockedOut, knockedOut = goat.IsKnockedOut });
				}
				var revive = goat.GetComponent<Interaction_CoopRevive>();
				if (!goat.IsKnockedOut || revive == null || !revive.enabled || Slots.Local.health.CurrentHP <= revive.reviveCost)
					return "{\"ok\":false,\"error\":\"cannot_revive\"}";
				revive.OnInteract(Slots.Local.state);
				return JsonConvert.SerializeObject(new { ok = !goat.IsKnockedOut, cost = revive.reviveCost });
			}

			case "DEAL_SELF_DMG":
			{
				float dmg = parts.Length > 1 && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float d) ? d : 1f;
				PlayerFarming local = Slots.Local;
				if (local == null || local.health == null)
					return "{\"ok\":false,\"error\":\"no_local_health\"}";
				local.health.DealDamage(dmg, local.gameObject, local.transform.position, BreakBlocking: true, Health.AttackTypes.Melee, dealDamageImmediately: true);
				return JsonConvert.SerializeObject(new { ok = true, hp = local.health.CurrentHP });
			}

			case "INTERACT_NEAREST":
			{
				PlayerFarming local = Slots.Local;
				if (local == null || local.interactor == null || local.interactor.CurrentInteraction == null)
					return "{\"ok\":false,\"error\":\"no_current_interaction\"}";
				local.interactor.CurrentInteraction.OnInteract(local.state);
				return JsonConvert.SerializeObject(new { ok = true, type = local.interactor.CurrentInteraction.GetType().Name });
			}

			case "SCREENSHOT":
			{
				if (parts.Length < 2)
					return "{\"ok\":false,\"error\":\"usage: SCREENSHOT path\"}";
				string path = line.Substring("SCREENSHOT".Length).Trim().Trim('"');
				string dir = Path.GetDirectoryName(path);
				if (!string.IsNullOrEmpty(dir))
					Directory.CreateDirectory(dir);
				ScreenCapture.CaptureScreenshot(path);
				return JsonConvert.SerializeObject(new { ok = true, path });
			}

			case "QUIT":
				Application.Quit();
				return "{\"ok\":true}";

			default:
				return JsonConvert.SerializeObject(new { ok = false, error = "unknown_command", verb });
		}
	}
}
