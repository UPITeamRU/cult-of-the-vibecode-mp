using System;
using System.Collections.Generic;
using System.Linq;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Net;
using UnityEngine;

namespace COTL_MP_Steam.Session;

internal sealed class RejectInfo
{
	public string Reason = "";

	public RejectKind Kind;

	public bool Structured;

	public string HostPluginVersion = "";

	public ushort HostProtocol;

	public string HostGameVersion = "";

	public List<ModParity.ModEntry> HostMods = new List<ModParity.ModEntry>();

	public List<string> MissingKeys = new List<string>();

	public List<ModParity.Row> ModRows = new List<ModParity.Row>();

	public List<ApiParity.MissingGroup> MissingGroups = new List<ApiParity.MissingGroup>();

	public string PluginVersion = Plugin.PluginVer;

	public ushort ProtocolVersion = Protocol.Version;

	public string GameVersion = Application.version;

	public string Pill => PillText(Kind);

	public int ModProblems => Enumerable.Count(ModRows, (ModParity.Row r) => r.IsProblem);

	public static string PillText(RejectKind kind)
	{
		return kind switch
		{
			RejectKind.Version => Lang.Get("MP/Reject/Version"), 
			RejectKind.Mods => Lang.Get("MP/Reject/Mods"), 
			RejectKind.ApiKeys => Lang.Get("MP/Reject/ApiKeys"), 
			RejectKind.HostAway => Lang.Get("MP/Reject/HostAway"), 
			_ => Lang.Get("MP/Reject/Other"), 
		};
	}

	public static void Write(NetWriter writer, string reason, RejectKind kind, List<string> missingKeys)
	{
		writer.WriteString(reason);
		writer.WriteByte((byte)kind);
		writer.WriteString(Plugin.PluginVer);
		writer.WriteUShort(Protocol.Version);
		writer.WriteString(Application.version);
		ModParity.Write(writer);
		List<string> list = missingKeys ?? new List<string>();
		int num = Math.Min(list.Count, 65535);
		writer.WriteUShort((ushort)num);
		for (int i = 0; i < num; i++)
		{
			writer.WriteString(list[i]);
		}
	}

	public static RejectInfo Read(NetReader reader)
	{
		RejectInfo rejectInfo = new RejectInfo
		{
			Reason = reader.ReadString()
		};
		if (reader.Remaining < 1)
		{
			return rejectInfo;
		}
		try
		{
			rejectInfo.Kind = (RejectKind)reader.ReadByte();
			if (reader.Remaining >= 2)
			{
				rejectInfo.HostPluginVersion = reader.ReadString();
			}
			if (reader.Remaining >= 2)
			{
				rejectInfo.HostProtocol = reader.ReadUShort();
			}
			if (reader.Remaining >= 2)
			{
				rejectInfo.HostGameVersion = reader.ReadString();
			}
			if (reader.Remaining >= 2)
			{
				rejectInfo.HostMods = ModParity.Read(reader);
				rejectInfo.Structured = true;
			}
			if (reader.Remaining >= 2)
			{
				rejectInfo.MissingKeys = ApiParity.ReadKeys(reader);
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("could not read the rest of the host's reject: " + ex.Message);
		}
		if (rejectInfo.Structured)
		{
			rejectInfo.ModRows = ModParity.Diff(rejectInfo.HostMods, ModParity.Local());
		}
		if (rejectInfo.MissingKeys.Count > 0)
		{
			rejectInfo.MissingGroups = ApiParity.GroupMissing(rejectInfo.MissingKeys, rejectInfo.HostMods);
		}
		return rejectInfo;
	}
}
