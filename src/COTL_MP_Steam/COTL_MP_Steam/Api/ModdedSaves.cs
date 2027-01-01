using System;
using System.Collections.Generic;
using System.Text;
using COTL_API.Saves;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using Data.Serialization;
using HarmonyLib;
using MessagePack;
using Newtonsoft.Json;

namespace COTL_MP_Steam.Api;

internal static class ModdedSaves
{
	public static void Register()
	{
		MpSession.Register(MsgId.ModSaves, OnModSaves);
		SaveAndLoad.OnLoadComplete = (Action)Delegate.Combine(SaveAndLoad.OnLoadComplete, new Action(CheckHandoff));
	}

	private static byte[] Encode(Type dataType, object data, out bool json)
	{
		json = false;
		try
		{
			return MessagePackSerializer.Serialize(dataType, data, MPSerialization.options);
		}
		catch (Exception)
		{
			json = true;
			return Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(data, dataType, MMSerialization.JsonSerializerSettings));
		}
	}

	private static object Decode(Type dataType, byte[] bytes, bool json)
	{
		if (!json)
		{
			return MessagePackSerializer.Deserialize(dataType, bytes, MPSerialization.options);
		}
		return JsonConvert.DeserializeObject(Encoding.UTF8.GetString(bytes), dataType, MMSerialization.JsonSerializerSettings);
	}

	private static void CheckHandoff()
	{
		if (MpSession.IsClient)
		{
			return;
		}
		foreach (KeyValuePair<string, BaseModdedSaveData> item in All())
		{
			BaseModdedSaveData value = item.Value;
			if (value.LoadOrder != ModdedSaveLoadOrder.LOAD_AFTER_SAVE_START)
			{
				continue;
			}
			Type type = DataType(value);
			object obj = AccessTools.Property(value.GetType(), "Data")?.GetValue(value);
			if (type == null)
			{
				continue;
			}
			if (obj == null)
			{
				MpLog.Info("modded save " + item.Key + " has no data loaded yet; not checked");
				continue;
			}
			try
			{
				byte[] array = Encode(type, obj, out var json);
				Decode(type, array, json);
				MpLog.Info(string.Format("modded save {0} is ready for a guest as {1} ({2} bytes)", item.Key, json ? "JSON" : "MessagePack", array.Length));
			}
			catch (Exception ex)
			{
				MpLog.Warn("modded save " + item.Key + " cannot be sent to a guest: " + ex.Message);
			}
		}
	}

	private static Dictionary<string, BaseModdedSaveData> All()
	{
		return (AccessTools.Field(typeof(ModdedSaveManager), "ModdedSaveDataList")?.GetValue(null) as Dictionary<string, BaseModdedSaveData>) ?? new Dictionary<string, BaseModdedSaveData>();
	}

	private static Type DataType(BaseModdedSaveData save)
	{
		Type type = save.GetType();
		while (type != null && (!type.IsGenericType || !(type.GetGenericTypeDefinition() == typeof(ModdedSaveData<>))))
		{
			type = type.BaseType;
		}
		if ((object)type == null)
		{
			return null;
		}
		return type.GetGenericArguments()[0];
	}

	public static void Send()
	{
		List<(string guid, string typeName, bool json, byte[] bytes)> entries = new List<(string, string, bool, byte[])>();
		foreach (KeyValuePair<string, BaseModdedSaveData> item2 in All())
		{
			BaseModdedSaveData value = item2.Value;
			if (value.LoadOrder != ModdedSaveLoadOrder.LOAD_AFTER_SAVE_START)
			{
				continue;
			}
			Type type = DataType(value);
			object obj = AccessTools.Property(value.GetType(), "Data")?.GetValue(value);
			if (type == null || obj == null)
			{
				continue;
			}
			try
			{
				byte[] item = Encode(type, obj, out var json);
				if (json)
				{
					MpLog.Info("modded save " + item2.Key + " has no MessagePack contract; sending it as JSON");
				}
				entries.Add((item2.Key, type.AssemblyQualifiedName, json, item));
			}
			catch (Exception ex)
			{
				MpLog.Warn("modded save " + item2.Key + " could not be serialised: " + ex.Message);
			}
		}
		MpSession.Send(MsgId.ModSaves, (NetWriter w) =>
		{
			w.WriteUShort((ushort)entries.Count);
			foreach (var item3 in entries)
			{
				w.WriteString(item3.guid);
				w.WriteString(item3.typeName);
				w.WriteBool(item3.json);
				w.WriteBytes(item3.bytes, 0, item3.bytes.Length);
			}
		}, reliable: true);
		MpLog.Info($"sent {entries.Count} modded save entries");
	}

	private static void OnModSaves(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		Dictionary<string, BaseModdedSaveData> dictionary = All();
		int num2 = 0;
		for (int i = 0; i < num; i++)
		{
			string text = reader.ReadString();
			string text2 = reader.ReadString();
			bool json = reader.ReadBool();
			byte[] bytes = reader.ReadBytes();
			if (!MpSession.IsClient || !dictionary.TryGetValue(text, out var value))
			{
				continue;
			}
			Type type = DataType(value);
			if (type == null || type.AssemblyQualifiedName != text2)
			{
				MpLog.Warn("modded save " + text + " has a different data type here; skipped");
				continue;
			}
			try
			{
				object obj = Decode(type, bytes, json);
				if (ApiParity.HasMaps)
				{
					SaveRemap.Apply(obj, ApiParity.Maps);
				}
				AccessTools.Property(value.GetType(), "Data")?.SetValue(value, obj);
				AccessTools.Property(value.GetType(), "IsLoaded")?.SetValue(value, true);
				value.OnLoadComplete?.Invoke();
				num2++;
			}
			catch (Exception ex)
			{
				MpLog.Warn("modded save " + text + " could not be applied: " + ex.Message);
			}
		}
		MpLog.Info($"applied {num2} of {num} modded save entries");
	}
}
