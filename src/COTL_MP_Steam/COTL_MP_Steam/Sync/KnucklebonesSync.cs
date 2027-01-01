using System;
using System.Collections;
using System.Collections.Generic;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using KnuckleBones;
using UnityEngine;
using src.UI.Menus;
using src.UINavigator;

namespace COTL_MP_Steam.Sync;

internal static class KnucklebonesSync
{
	private const float WaitSeconds = 60f;

	private const float MatchRadius = 6f;

	internal static bool Replaying;

	private static KBGameScreen _screen;

	private static bool _coinFlipWanted;

	private static bool _haveCoinFlip;

	private static bool _lambFirst;

	private static readonly Queue<int> Rolls = new Queue<int>();

	private static readonly Queue<int> LambColumns = new Queue<int>();

	private static readonly Queue<int> GoatColumns = new Queue<int>();

	private static bool _ended;

	private static float _nextRefusedNotice;

	private static bool Shared
	{
		get
		{
			if (MpSession.Connected && (UnityEngine.Object)(object)_screen != null)
			{
				return _screen._isCoop;
			}
			return false;
		}
	}

	public static void Register()
	{
		MpSession.Register(MsgId.KnucklebonesStart, OnStart);
		MpSession.Register(MsgId.KnucklebonesTurn, OnTurn);
		MpSession.Register(MsgId.KnucklebonesRoll, OnRoll);
		MpSession.Register(MsgId.KnucklebonesPlace, OnPlace);
		MpSession.Register(MsgId.KnucklebonesEnd, OnEnd);
		MpSession.OnStopped += Forget;
	}

	private static void Forget()
	{
		_screen = null;
		_coinFlipWanted = false;
		_haveCoinFlip = false;
		_ended = false;
		Rolls.Clear();
		LambColumns.Clear();
		GoatColumns.Clear();
	}

	public static bool GuestMayNotDeal(StateMachine state)
	{
		if (!MpSession.IsClient || !MpSession.Connected || Replaying)
		{
			return true;
		}
		PlayerFarming local = Slots.Local;
		if (local == null || state == null || state.gameObject != local.gameObject)
		{
			return true;
		}
		if (Time.unscaledTime >= _nextRefusedNotice)
		{
			_nextRefusedNotice = Time.unscaledTime + 3f;
			MpSession.Say("the host deals the knucklebones");
		}
		return false;
	}

	public static void LocalStartedCoop(Interaction interaction, StateMachine state, bool building)
	{
		if (!MpSession.IsHost || !MpSession.Connected || Replaying || interaction == null)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		if (!(local == null) && !(state == null) && !(state.gameObject != local.gameObject))
		{
			Forget();
			Vector3 position = interaction.transform.position;
			MpSession.Send(MsgId.KnucklebonesStart, (NetWriter w) =>
			{
				w.WriteVector3(position);
				w.WriteBool(building);
			}, reliable: true);
			MpLog.Info("started a knucklebones match against " + MpSession.PeerName);
		}
	}

	private static void OnStart(NetReader reader)
	{
		Vector3 vector = reader.ReadVector3();
		bool flag = reader.ReadBool();
		if (!MpSession.IsClient)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		if (local == null || local.state == null)
		{
			MpLog.Warn("the host started knucklebones but there is no local player to sit down");
			return;
		}
		Interaction interaction = null;
		float num = 36f;
		Interaction[] array = UnityEngine.Object.FindObjectsOfType<Interaction>();
		foreach (Interaction interaction2 in array)
		{
			if (!(interaction2 == null) && (flag ? (interaction2 is Interaction_KnucklebonesBuilding) : (interaction2 is Interaction_Knucklebones)))
			{
				float sqrMagnitude = (interaction2.transform.position - vector).sqrMagnitude;
				if (!(sqrMagnitude >= num))
				{
					interaction = interaction2;
					num = sqrMagnitude;
				}
			}
		}
		if (interaction == null)
		{
			MpLog.Warn($"no knucklebones table near {vector} to join {MpSession.PeerName} at");
			return;
		}
		Forget();
		Replaying = true;
		try
		{
			interaction.OnSecondaryInteract(local.state);
			MpLog.Info("joining " + MpSession.PeerName + "'s knucklebones match");
		}
		catch (Exception ex)
		{
			MpLog.Warn("joining the knucklebones match: " + ex.Message);
		}
		finally
		{
			Replaying = false;
		}
	}

	public static bool BeforeGameLoop(KBGameScreen screen)
	{
		_screen = screen;
		if ((UnityEngine.Object)(object)screen == null || !MpSession.Connected || !screen._isCoop)
		{
			_coinFlipWanted = false;
			return true;
		}
		_ended = false;
		if (MpSession.IsHost)
		{
			_coinFlipWanted = true;
			return true;
		}
		((MonoBehaviour)(object)screen).StartCoroutine(GuestGameLoop(screen));
		return false;
	}

	private static IEnumerator GuestGameLoop(KBGameScreen screen)
	{
		float deadline = Time.realtimeSinceStartup + 60f;
		while (!_haveCoinFlip && Time.realtimeSinceStartup < deadline)
		{
			yield return null;
		}
		if (!_haveCoinFlip)
		{
			MpLog.Warn(MpSession.PeerName + " never said who rolls first; guessing the lamb");
		}
		_coinFlipWanted = true;
		((MonoBehaviour)(object)screen).StartCoroutine(screen.DoGameLoop());
	}

	public static void CoinFlipped(ref bool result)
	{
		if (!_coinFlipWanted)
		{
			return;
		}
		_coinFlipWanted = false;
		if (!Shared)
		{
			return;
		}
		if (MpSession.IsHost)
		{
			_lambFirst = result;
			_haveCoinFlip = true;
			bool first = result;
			MpSession.Send(MsgId.KnucklebonesTurn, (NetWriter w) =>
			{
				w.WriteBool(first);
			}, reliable: true);
			MpLog.Info("knucklebones: " + (result ? "we" : MpSession.PeerName) + " roll first");
		}
		else
		{
			result = _lambFirst;
			MpLog.Info("knucklebones: " + (result ? MpSession.PeerName : "we") + " roll first");
		}
	}

	private static void OnTurn(NetReader reader)
	{
		bool lambFirst = reader.ReadBool();
		if (MpSession.IsClient)
		{
			_lambFirst = lambFirst;
			_haveCoinFlip = true;
		}
	}

	public static void BeforeTurn(KBGameScreen screen, ref IEnumerator result)
	{
		if (MpSession.IsClient && Shared && !((UnityEngine.Object)(object)screen != (UnityEngine.Object)(object)_screen) && result != null)
		{
			result = GuestTurn(result);
		}
	}

	private static IEnumerator GuestTurn(IEnumerator original)
	{
		float deadline = Time.realtimeSinceStartup + 60f;
		while (Rolls.Count == 0 && !_ended && Time.realtimeSinceStartup < deadline)
		{
			yield return null;
		}
		if (Rolls.Count == 0 && !_ended)
		{
			MpLog.Warn(MpSession.PeerName + "'s knucklebones roll never arrived; rolling our own");
		}
		yield return original;
	}

	public static void BeforeRoll(ref int luckyRoll)
	{
		if (!Shared)
		{
			return;
		}
		if (MpSession.IsHost)
		{
			int value = ((luckyRoll >= 0) ? (luckyRoll + 1) : UnityEngine.Random.Range(1, 7));
			luckyRoll = value - 1;
			MpSession.Send(MsgId.KnucklebonesRoll, (NetWriter w) =>
			{
				w.WriteByte((byte)value);
			}, reliable: true);
		}
		else if (Rolls.Count != 0)
		{
			luckyRoll = Rolls.Dequeue() - 1;
		}
	}

	private static void OnRoll(NetReader reader)
	{
		byte item = reader.ReadByte();
		if (MpSession.IsClient)
		{
			Rolls.Enqueue(item);
		}
	}

	public static void BeforeSelectTub(KBPlayer side, Dice dice, ref IEnumerator result)
	{
		if (Shared && !(side == null) && result != null)
		{
			PlayerFarming local = Slots.Local;
			bool flag = local != null && side.playerFarming == local;
			result = (flag ? ReportOurPick(side, dice, result) : TakeTheirPick(side, dice));
		}
	}

	private static IEnumerator ReportOurPick(KBPlayer side, Dice dice, IEnumerator original)
	{
		yield return original;
		int column = ColumnHolding(side, dice);
		if (column >= 0)
		{
			bool lambSide = side.playerFarming != null && side.playerFarming.isLamb && !side.playerFarming.IsGoat;
			MpSession.Send(MsgId.KnucklebonesPlace, (NetWriter w) =>
			{
				w.WriteBool(lambSide);
				w.WriteByte((byte)column);
			}, reliable: true);
		}
	}

	private static IEnumerator TakeTheirPick(KBPlayer side, Dice dice)
	{
		Queue<int> queue = ((side.playerFarming != null && side.playerFarming.isLamb && !side.playerFarming.IsGoat) ? LambColumns : GoatColumns);
		float deadline = Time.realtimeSinceStartup + 60f;
		while (queue.Count == 0 && !_ended && Time.realtimeSinceStartup < deadline)
		{
			yield return null;
		}
		List<KBDiceTub> diceTubs = side.DiceTubs;
		if (diceTubs == null || diceTubs.Count == 0)
		{
			yield break;
		}
		int num = ((queue.Count > 0) ? queue.Dequeue() : FirstOpen(side));
		if (num < 0 || num >= diceTubs.Count)
		{
			num = FirstOpen(side);
		}
		if (num < 0)
		{
			MpLog.Warn(MpSession.PeerName + " placed a die but every column here is full");
			yield break;
		}
		Replaying = true;
		try
		{
			diceTubs[num].TrySelectTub();
		}
		finally
		{
			Replaying = false;
		}
		yield return ((KBPlayerBase)side).FinishTubSelection(dice, diceTubs[num]);
	}

	private static void OnPlace(NetReader reader)
	{
		bool flag = reader.ReadBool();
		byte item = reader.ReadByte();
		(flag ? LambColumns : GoatColumns).Enqueue(item);
	}

	private static int ColumnHolding(KBPlayer side, Dice dice)
	{
		List<KBDiceTub> diceTubs = side.DiceTubs;
		if (diceTubs == null || dice == null)
		{
			return -1;
		}
		for (int i = 0; i < diceTubs.Count; i++)
		{
			if (diceTubs[i]?.Dice != null && diceTubs[i].Dice.Contains(dice))
			{
				return i;
			}
		}
		MpLog.Warn("could not tell which knucklebones column we played; the peer's board may drift");
		return -1;
	}

	private static int FirstOpen(KBPlayer side)
	{
		List<KBDiceTub> diceTubs = side.DiceTubs;
		if (diceTubs == null)
		{
			return -1;
		}
		for (int i = 0; i < diceTubs.Count; i++)
		{
			if (diceTubs[i] != null && diceTubs[i].Dice != null && diceTubs[i].Dice.Count < 3)
			{
				return i;
			}
		}
		return -1;
	}

	public static void LocalFinished(UIKnuckleBonesController.KnucklebonesResult result)
	{
		if (Shared && !Replaying && !_ended)
		{
			_ended = true;
			if (result == UIKnuckleBonesController.KnucklebonesResult.Quit)
			{
				MpSession.Send(MsgId.KnucklebonesEnd, (NetWriter w) =>
				{
				}, reliable: true);
				MpLog.Info("left the knucklebones match; told " + MpSession.PeerName);
			}
		}
	}

	public static void BoardClosed()
	{
		_screen = null;
		_coinFlipWanted = false;
	}

	private static void OnEnd(NetReader reader)
	{
		if (_ended || !Shared)
		{
			return;
		}
		_ended = true;
		MpLog.Info(MpSession.PeerName + " left the knucklebones match; closing ours");
		Replaying = true;
		try
		{
			UINavigatorNew instance = MonoSingleton<UINavigatorNew>.Instance;
			if (instance != null)
			{
				instance.Clear();
			}
			((MonoBehaviour)(object)_screen).StopAllCoroutines();
			_screen.OnMatchFinished?.Invoke(UIKnuckleBonesController.KnucklebonesResult.Quit);
		}
		catch (Exception ex)
		{
			MpLog.Warn("closing the knucklebones board: " + ex.Message);
		}
		finally
		{
			Replaying = false;
		}
	}
}
