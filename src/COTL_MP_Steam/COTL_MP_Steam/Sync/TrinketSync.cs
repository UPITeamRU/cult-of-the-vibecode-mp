using System.Collections.Generic;
using System.Text;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class TrinketSync
{
	private const float CheckInterval = 0.5f;

	private static string _lastSent = "";

	private static float _nextCheck;

	public static void Register()
	{
		MpSession.Register(MsgId.Trinkets, OnTrinkets);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			_lastSent = "";
		};
	}

	private static void Tick()
	{
		if (!MpSession.Connected || Time.unscaledTime < _nextCheck)
		{
			return;
		}
		_nextCheck = Time.unscaledTime + 0.5f;
		PlayerFarming local = Slots.Local;
		if (local == null || local.RunTrinkets == null)
		{
			return;
		}
		string text = Signature(local);
		if (text == _lastSent)
		{
			return;
		}
		_lastSent = text;
		TarotCards.TarotCard[] cards = local.RunTrinkets.ToArray();
		MpSession.Send(MsgId.Trinkets, (NetWriter w) =>
		{
			w.WriteByte((byte)Mathf.Min(cards.Length, 255));
			for (int i = 0; i < cards.Length && i < 255; i++)
			{
				w.WriteInt((int)cards[i].CardType);
				w.WriteByte((byte)Mathf.Clamp(cards[i].UpgradeIndex, 0, 255));
			}
		}, reliable: true);
	}

	private static string Signature(PlayerFarming player)
	{
		StringBuilder stringBuilder = new StringBuilder();
		foreach (TarotCards.TarotCard runTrinket in player.RunTrinkets)
		{
			if (runTrinket != null)
			{
				stringBuilder.Append((int)runTrinket.CardType).Append(':').Append(runTrinket.UpgradeIndex)
					.Append(',');
			}
		}
		return stringBuilder.ToString();
	}

	private static void OnTrinkets(NetReader reader)
	{
		byte b = reader.ReadByte();
		PlayerFarming remote = Slots.Remote;
		List<TarotCards.TarotCard> list = ((remote != null) ? remote.RunTrinkets : null);
		list?.Clear();
		for (int i = 0; i < b; i++)
		{
			TarotCards.Card type = (TarotCards.Card)reader.ReadInt();
			byte upgrade = reader.ReadByte();
			list?.Add(new TarotCards.TarotCard(type, upgrade));
		}
		if (list != null)
		{
			MpLog.Info($"{MpSession.PeerName} now holds {b} tarot card(s)");
		}
	}
}
