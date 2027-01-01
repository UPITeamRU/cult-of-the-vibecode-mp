using System.Collections.Generic;
using System.Linq;
using COTL_MP_Steam.Net;
using Steamworks;

namespace COTL_MP_Steam.Session;

internal static class DlcParity
{
	internal struct Dlc
	{
		public uint AppId;

		public string Name;

		public string AuthenticateMethod;
	}

	internal static readonly Dlc[] Known = new Dlc[29]
	{
		new Dlc
		{
			AppId = 2015880u,
			Name = "Cultist Edition",
			AuthenticateMethod = "AuthenticateCultistDLC"
		},
		new Dlc
		{
			AppId = 2331540u,
			Name = "Heretic Pack",
			AuthenticateMethod = "AuthenticateHereticDLC"
		},
		new Dlc
		{
			AppId = 2646130u,
			Name = "Sinful Pack",
			AuthenticateMethod = "AuthenticateSinfulDLC"
		},
		new Dlc
		{
			AppId = 2890190u,
			Name = "Pilgrim Pack",
			AuthenticateMethod = "AuthenticatePilgrimDLC"
		},
		new Dlc
		{
			AppId = 2013550u,
			Name = "Pre-purchase bonus",
			AuthenticateMethod = "AuthenticatePrePurchaseDLC"
		},
		new Dlc
		{
			AppId = 1944680u,
			Name = "Plush bonus",
			AuthenticateMethod = "AuthenticatePlushBonusDLC"
		},
		new Dlc
		{
			AppId = 2202626u,
			Name = "PAX bonus",
			AuthenticateMethod = "AuthenticatePAXDLC"
		},
		new Dlc
		{
			AppId = 3840050u,
			Name = "Woolhaven",
			AuthenticateMethod = "AuthenticateMajorDLC"
		},
		new Dlc
		{
			AppId = 3017350u,
			Name = "Support a Streamer",
			AuthenticateMethod = "AuthenticateSupportStreamer"
		},
		new Dlc
		{
			AppId = 2090901u,
			Name = "Twitch drop 1",
			AuthenticateMethod = "AuthenticateTwitchDrop1"
		},
		new Dlc
		{
			AppId = 2071370u,
			Name = "Twitch drop 2",
			AuthenticateMethod = "AuthenticateTwitchDrop2"
		},
		new Dlc
		{
			AppId = 2090900u,
			Name = "Twitch drop 3",
			AuthenticateMethod = "AuthenticateTwitchDrop3"
		},
		new Dlc
		{
			AppId = 2202621u,
			Name = "Twitch drop 4",
			AuthenticateMethod = "AuthenticateTwitchDrop4"
		},
		new Dlc
		{
			AppId = 2202620u,
			Name = "Twitch drop 5",
			AuthenticateMethod = "AuthenticateTwitchDrop5"
		},
		new Dlc
		{
			AppId = 2202622u,
			Name = "Twitch drop 6",
			AuthenticateMethod = "AuthenticateTwitchDrop6"
		},
		new Dlc
		{
			AppId = 2202623u,
			Name = "Twitch drop 7",
			AuthenticateMethod = "AuthenticateTwitchDrop7"
		},
		new Dlc
		{
			AppId = 2202624u,
			Name = "Twitch drop 8",
			AuthenticateMethod = "AuthenticateTwitchDrop8"
		},
		new Dlc
		{
			AppId = 2202625u,
			Name = "Twitch drop 9",
			AuthenticateMethod = "AuthenticateTwitchDrop9"
		},
		new Dlc
		{
			AppId = 2647140u,
			Name = "Twitch drop 10",
			AuthenticateMethod = "AuthenticateTwitchDrop10"
		},
		new Dlc
		{
			AppId = 2647150u,
			Name = "Twitch drop 11",
			AuthenticateMethod = "AuthenticateTwitchDrop11"
		},
		new Dlc
		{
			AppId = 2647160u,
			Name = "Twitch drop 12",
			AuthenticateMethod = "AuthenticateTwitchDrop12"
		},
		new Dlc
		{
			AppId = 2945130u,
			Name = "Twitch drop 13",
			AuthenticateMethod = "AuthenticateTwitchDrop13"
		},
		new Dlc
		{
			AppId = 2945140u,
			Name = "Twitch drop 14",
			AuthenticateMethod = "AuthenticateTwitchDrop14"
		},
		new Dlc
		{
			AppId = 2945120u,
			Name = "Twitch drop 15",
			AuthenticateMethod = "AuthenticateTwitchDrop15"
		},
		new Dlc
		{
			AppId = 4153010u,
			Name = "Twitch drop 16",
			AuthenticateMethod = "AuthenticateTwitchDrop16"
		},
		new Dlc
		{
			AppId = 4153020u,
			Name = "Twitch drop 17",
			AuthenticateMethod = "AuthenticateTwitchDrop17"
		},
		new Dlc
		{
			AppId = 4153030u,
			Name = "Twitch drop 18",
			AuthenticateMethod = "AuthenticateTwitchDrop18"
		},
		new Dlc
		{
			AppId = 4153040u,
			Name = "Twitch drop 19",
			AuthenticateMethod = "AuthenticateTwitchDrop19"
		},
		new Dlc
		{
			AppId = 4153050u,
			Name = "Twitch drop 20",
			AuthenticateMethod = "AuthenticateTwitchDrop20"
		}
	};

	private static List<uint> _owned;

	private static HashSet<uint> _hostOwned;

	public static bool MirroringHost
	{
		get
		{
			if (MpSession.IsClient)
			{
				return _hostOwned != null;
			}
			return false;
		}
	}

	public static void Register()
	{
		MpSession.OnStopped += () =>
		{
			_hostOwned = null;
		};
	}

	public static bool HostOwns(uint appId)
	{
		if (_hostOwned != null)
		{
			return _hostOwned.Contains(appId);
		}
		return false;
	}

	public static List<uint> Owned()
	{
		if (_owned != null)
		{
			return _owned;
		}
		_owned = new List<uint>();
		if (!SteamAPI.IsSteamRunning())
		{
			return _owned;
		}
		Dlc[] known = Known;
		for (int i = 0; i < known.Length; i++)
		{
			Dlc dlc = known[i];
			if (SteamApps.BIsSubscribedApp(new AppId_t(dlc.AppId)))
			{
				_owned.Add(dlc.AppId);
			}
		}
		return _owned;
	}

	public static void Write(NetWriter writer)
	{
		List<uint> list = Owned();
		writer.WriteUShort((ushort)list.Count);
		foreach (uint item in list)
		{
			writer.WriteUInt(item);
		}
	}

	public static List<uint> Read(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		List<uint> list = new List<uint>(num);
		for (int i = 0; i < num; i++)
		{
			list.Add(reader.ReadUInt());
		}
		return list;
	}

	public static void ReceiveHostOwnership(NetReader reader)
	{
		List<uint> list = Read(reader);
		_hostOwned = new HashSet<uint>(list);
		string text = Compare(Owned(), list);
		MpLog.Info((text == null) ? "DLC ownership matches the host's" : ("mirroring the host's DLC ownership for this session (" + text + ")"));
		LogSessionDlc(list);
	}

	public static void LogSessionDlc(List<uint> active)
	{
		List<string> list = active.Select(Name).ToList();
		MpLog.Info((list.Count == 0) ? "session DLC: none" : string.Format("session DLC ({0} of {1}): {2}", list.Count, Known.Length, string.Join(", ", list)));
	}

	public static string Compare(List<uint> guest)
	{
		return Compare(guest, Owned());
	}

	private static string Compare(List<uint> guest, List<uint> host)
	{
		HashSet<uint> hostSet = new HashSet<uint>(host);
		HashSet<uint> guestSet = new HashSet<uint>(guest);
		List<string> list = hostSet.Where((uint id) => !guestSet.Contains(id)).Select(Name).ToList();
		List<string> list2 = guestSet.Where((uint id) => !hostSet.Contains(id)).Select(Name).ToList();
		if (list.Count == 0 && list2.Count == 0)
		{
			return null;
		}
		List<string> list3 = new List<string>();
		if (list.Count > 0)
		{
			list3.Add("guest lacks " + Describe(list));
		}
		if (list2.Count > 0)
		{
			list3.Add("host lacks " + Describe(list2));
		}
		return string.Join("; ", list3);
	}

	private static string Name(uint id)
	{
		Dlc[] known = Known;
		for (int i = 0; i < known.Length; i++)
		{
			Dlc dlc = known[i];
			if (dlc.AppId == id)
			{
				return dlc.Name;
			}
		}
		return $"app {id}";
	}

	private static string Describe(List<string> names)
	{
		List<string> list = names.Take(4).ToList();
		string text = string.Join(", ", list);
		if (names.Count > list.Count)
		{
			text += $" and {names.Count - list.Count} more";
		}
		return text;
	}
}
