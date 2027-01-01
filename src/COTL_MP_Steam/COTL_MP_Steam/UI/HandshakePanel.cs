using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Content;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

internal static class HandshakePanel
{
	private const int LayerOffset = 50;

	private const float Pad = 22f;

	private const float Inner = 1196f;

	private const float SectionTitle = 34f;

	private const float SectionGap = 8f;

	private const float FooterHeight = 76f;

	private const float ProgressHeight = 62f;

	private const float BarOnlyHeight = 30f;

	private const float StepsHeight = 42f;

	private const float StepCircle = 22f;

	private const float StepGap = 8f;

	private const float StepSeparator = 80f;

	private const float StepText = 15f;

	private const float StepSegment = 0.26f;

	private const float StepSpeed = 0.55f;

	private const float ArrivedSeconds = 2f;

	private const float RateWidth = 260f;

	private const int ModRowsMax = 8;

	private const int ContentRowsMax = 6;

	private const float MessageWidth = 620f;

	private const float MessagePadX = 48f;

	private const int MessageIcon = 64;

	private const float CopiedSeconds = 1.5f;

	private const float RateSampleSeconds = 0.5f;

	private const float RateWindowSeconds = 4f;

	private const string PlayerSkins = "PlayerSkins";

	private const string WorldText = "Host's world, fetched every join";

	private static readonly object Owner = new object();

	private static RectTransform _layer;

	private static RectTransform _panel;

	private static RectTransform _body;

	private static string _host = "";

	private static RejectInfo _reject;

	private static SessionEnd _end;

	private static ContentReport _report;

	private static bool _tweakerMissing;

	private static Action _onDownload;

	private static Action _onCancel;

	private static float _downloadStarted;

	private static float _downloadEnded;

	private static bool _saveReceiving;

	private static float _pulse;

	private static float _arrivedAt;

	private static TextMeshProUGUI _progressLeft;

	private static TextMeshProUGUI _progressRight;

	private static ProgressBar _bar;

	private static TextLink _copy;

	private static ModButton _copyButton;

	private static float _copiedUntil;

	private static long _lastBytes = -1L;

	private static int _lastFiles = -1;

	private static string _lastFile;

	private static string _rateText = "";

	private static float _nextSample;

	private static readonly Queue<KeyValuePair<float, long>> Samples = new Queue<KeyValuePair<float, long>>();

	private static string _okMark;

	private static TableColumn[] ModColumns => new TableColumn[4]
	{
		new TableColumn(Lang.Get("MP/Join/Column/Mod"), 0.26f),
		new TableColumn(Lang.Get("MP/Join/Column/Yours"), 0.2f),
		new TableColumn(Lang.Get("MP/Join/Column/Host"), 0.2f),
		new TableColumn(Lang.Get("MP/Join/Column/Status"), 0.34f)
	};

	private static TableColumn[] DownloadColumns => new TableColumn[3]
	{
		new TableColumn(Lang.Get("MP/Join/Column/Folder"), 0.4f),
		new TableColumn(Lang.Get("MP/Join/Column/Size"), 0.14f, right: true),
		new TableColumn(Lang.Get("MP/Join/Column/Status"), 0.46f)
	};

	private static string CopyLabel => Lang.Get("MP/Join/CopyReport");

	public static bool Showing => _panel != null;

	public static HandshakeState State { get; private set; }

	private static bool Blocked
	{
		get
		{
			HandshakeState state = State;
			if ((uint)state <= 3u || state == HandshakeState.DownloadIncomplete)
			{
				return true;
			}
			return false;
		}
	}

	private static bool InDownloadFlow
	{
		get
		{
			HandshakeState state = State;
			if ((uint)(state - 4) <= 1u)
			{
				return true;
			}
			return false;
		}
	}

	private static bool InJoining
	{
		get
		{
			HandshakeState state = State;
			if ((uint)(state - 8) <= 3u)
			{
				return true;
			}
			return false;
		}
	}

	private static bool CanCancelJoin
	{
		get
		{
			HandshakeState state = State;
			if ((uint)(state - 8) <= 2u)
			{
				return true;
			}
			return false;
		}
	}

	private static bool JoiningIndeterminate
	{
		get
		{
			if (State != HandshakeState.JoiningManifest)
			{
				if (State == HandshakeState.JoiningSave)
				{
					return !_saveReceiving;
				}
				return false;
			}
			return true;
		}
	}

	private static bool JoiningHasLine
	{
		get
		{
			if (State != HandshakeState.JoiningContent && (State != HandshakeState.JoiningSave || !_saveReceiving))
			{
				return State == HandshakeState.JoiningLoad;
			}
			return true;
		}
	}

	private static int StepIndex => State switch
	{
		HandshakeState.JoiningSave => 1, 
		HandshakeState.JoiningLoad => 2, 
		_ => 0, 
	};

	private static bool IsReject
	{
		get
		{
			HandshakeState state = State;
			if ((uint)state <= 2u)
			{
				return true;
			}
			return false;
		}
	}

	private static Tone Tone
	{
		get
		{
			if (State != HandshakeState.Ended || _end == null)
			{
				if (!InJoining)
				{
					if (!Blocked)
					{
						if (State != HandshakeState.RestartRequired)
						{
							return Tone.Warn;
						}
						return Tone.Info;
					}
					return Tone.Bad;
				}
				return Tone.Ok;
			}
			return _end.Tone;
		}
	}

	private static string Host
	{
		get
		{
			if (!string.IsNullOrEmpty(_host))
			{
				return _host;
			}
			return Lang.Get("MP/Join/TheHost");
		}
	}

	private static string HostSubject
	{
		get
		{
			if (!string.IsNullOrEmpty(_host))
			{
				return _host;
			}
			return Lang.Get("MP/Join/TheHostSubject");
		}
	}

	private static bool IsMessage
	{
		get
		{
			switch (State)
			{
			case HandshakeState.VersionMismatch:
			case HandshakeState.MissingContentMods:
			case HandshakeState.InstallMod:
			case HandshakeState.DownloadIncomplete:
			case HandshakeState.RestartRequired:
			case HandshakeState.Ended:
				return true;
			default:
				return false;
			}
		}
	}

	private static bool HasProgress
	{
		get
		{
			HandshakeState state = State;
			if ((uint)(state - 5) <= 2u || (uint)(state - 9) <= 2u)
			{
				return true;
			}
			return false;
		}
	}

	private static int FilesExpected
	{
		get
		{
			if (_report == null || _report.FilesExpected <= 0)
			{
				return FileTransfer.FilesExpected;
			}
			return _report.FilesExpected;
		}
	}

	private static bool PluginDiffers
	{
		get
		{
			if (_reject != null && _reject.HostPluginVersion.Length > 0)
			{
				if (!(_reject.HostPluginVersion != _reject.PluginVersion))
				{
					return _reject.HostProtocol != _reject.ProtocolVersion;
				}
				return true;
			}
			return false;
		}
	}

	private static bool GameDiffers
	{
		get
		{
			if (_reject != null && _reject.HostGameVersion.Length > 0)
			{
				return _reject.HostGameVersion != _reject.GameVersion;
			}
			return false;
		}
	}

	private static string OkMark
	{
		get
		{
			if (_okMark != null)
			{
				return _okMark;
			}
			TMP_FontAsset bodyFont = Ui.BodyFont;
			bool flag = false;
			try
			{
				flag = bodyFont != null && bodyFont.HasCharacter('✓', searchFallbacks: true, tryAddCharacter: true);
			}
			catch
			{
				flag = false;
			}
			return _okMark = (flag ? "✓" : "•");
		}
	}

	public static void Register()
	{
		MpSession.OnRejected += OnRejected;
		MpSession.OnStopped += OnSessionStopped;
	}

	private static void OnRejected(RejectInfo info)
	{
		if (ShowReject(info))
		{
			MpSession.SuppressNextNotice = true;
		}
	}

	internal static bool ShowReject(RejectInfo info)
	{
		if (info == null || !info.Structured)
		{
			return false;
		}
		HandshakeState state;
		switch (info.Kind)
		{
		case RejectKind.Version:
			state = HandshakeState.VersionMismatch;
			break;
		case RejectKind.Mods:
			state = HandshakeState.ModMismatch;
			break;
		case RejectKind.ApiKeys:
			state = HandshakeState.MissingContentMods;
			break;
		default:
			return false;
		}
		_reject = info;
		_report = null;
		_tweakerMissing = false;
		_onDownload = (_onCancel = null);
		return Show(state);
	}

	private static void OnSessionStopped()
	{
		if (Showing && (InDownloadFlow || InJoining))
		{
			Hide();
		}
	}

	public static bool ShowJoining()
	{
		return ShowJoin(HandshakeState.JoiningManifest, null);
	}

	public static bool ShowFetching(ContentReport report)
	{
		return ShowJoin(HandshakeState.JoiningContent, report);
	}

	public static bool ShowReceivingSave(ContentReport report)
	{
		return ShowJoin(HandshakeState.JoiningSave, report);
	}

	public static bool ShowLoading()
	{
		return ShowJoin(HandshakeState.JoiningLoad, _report);
	}

	private static bool ShowJoin(HandshakeState state, ContentReport report)
	{
		_reject = null;
		_tweakerMissing = false;
		_report = report;
		_onDownload = null;
		_onCancel = CancelJoin;
		_saveReceiving = state == HandshakeState.JoiningSave && SaveHandoff.Receiving;
		_arrivedAt = 0f;
		_pulse = 0f;
		if (state == HandshakeState.JoiningContent || state == HandshakeState.JoiningSave)
		{
			ResetSampling();
		}
		return Show(state);
	}

	private static void ResetSampling()
	{
		Samples.Clear();
		_rateText = "";
		_nextSample = 0f;
		_lastBytes = -1L;
		_lastFiles = -1;
		_lastFile = null;
	}

	private static void CancelJoin()
	{
		MpSession.Stop("left while joining");
	}

	public static bool ShowInstall(ContentReport report)
	{
		_reject = null;
		_report = report;
		_tweakerMissing = false;
		_onDownload = (_onCancel = null);
		return Show(HandshakeState.InstallMod);
	}

	public static bool ShowTweakerMissing()
	{
		_reject = null;
		_report = null;
		_tweakerMissing = true;
		_onDownload = (_onCancel = null);
		return Show(HandshakeState.InstallMod);
	}

	public static bool ShowDownloads(ContentReport report, Action onDownload, Action onCancel)
	{
		if (report == null)
		{
			return false;
		}
		_reject = null;
		_report = report;
		_tweakerMissing = false;
		_onDownload = onDownload;
		_onCancel = onCancel;
		_downloadStarted = 0f;
		return Show(HandshakeState.DownloadsRequired);
	}

	public static bool ShowIncomplete(ContentReport report)
	{
		if (report == null)
		{
			return false;
		}
		_report = report;
		_downloadEnded = Time.realtimeSinceStartup;
		_onDownload = (_onCancel = null);
		return Show(HandshakeState.DownloadIncomplete);
	}

	public static bool ShowRestart(ContentReport report)
	{
		if (report == null)
		{
			return false;
		}
		_report = report;
		_downloadEnded = Time.realtimeSinceStartup;
		_onDownload = (_onCancel = null);
		return Show(HandshakeState.RestartRequired);
	}

	public static bool ShowEnded(SessionEnd end, string host)
	{
		if (end == null || end.Kind != EndKind.Panel)
		{
			return false;
		}
		_reject = null;
		_report = null;
		_tweakerMissing = false;
		_onDownload = (_onCancel = null);
		_end = end;
		if (!string.IsNullOrEmpty(host))
		{
			_host = host;
		}
		else if (!Showing)
		{
			_host = "";
		}
		return Show(HandshakeState.Ended);
	}

	public static void DownloadFinished()
	{
		if (Showing && (InDownloadFlow || InJoining))
		{
			ShowReceivingSave(_report);
		}
	}

	public static void Hide()
	{
		if (_panel != null)
		{
			UnityEngine.Object.Destroy(_panel.gameObject);
		}
		_panel = null;
		ClearRefs();
		if (_layer != null)
		{
			_layer.gameObject.SetActive(value: false);
		}
		InputLock.Release(Owner);
		_onDownload = (_onCancel = null);
		_reject = null;
		_end = null;
		_report = null;
		_tweakerMissing = false;
		_saveReceiving = false;
		_arrivedAt = 0f;
	}

	private static void ClearRefs()
	{
		_progressLeft = (_progressRight = null);
		_bar = null;
		_pulse = 0f;
		_copy = null;
		_copyButton = null;
		_copiedUntil = 0f;
	}

	private static bool Show(HandshakeState state)
	{
		try
		{
			string peerName = MpSession.PeerName;
			if (!string.IsNullOrEmpty(peerName))
			{
				_host = peerName;
			}
			else if (!Showing)
			{
				_host = "";
			}
			State = state;
			Build();
			if (state == HandshakeState.JoiningLoad)
			{
				InputLock.Release(Owner);
			}
			else
			{
				InputLock.Hold(Owner);
			}
			MpLog.Info("handshake panel: " + PillText());
			return true;
		}
		catch (Exception ex)
		{
			MpLog.Error("could not show the handshake panel: " + ex);
			Hide();
			return false;
		}
	}

	internal static void Tick()
	{
		if (_panel == null)
		{
			return;
		}
		if (State != HandshakeState.JoiningLoad)
		{
			InputLock.Reassert();
		}
		if (_copiedUntil > 0f && Time.realtimeSinceStartup >= _copiedUntil)
		{
			_copiedUntil = 0f;
			_copy?.SetLabel(CopyLabel);
			_copyButton?.SetLabel(CopyLabel);
		}
		if (Input.GetKeyDown(KeyCode.Escape))
		{
			if (InDownloadFlow || CanCancelJoin)
			{
				Cancel();
			}
			else if (!InJoining)
			{
				Hide();
			}
			return;
		}
		HandshakeState state = State;
		if ((state == HandshakeState.Downloading || state == HandshakeState.JoiningContent) ? true : false)
		{
			UpdateDownload(force: false);
		}
		else if (State == HandshakeState.JoiningSave)
		{
			UpdateSave();
		}
		else if (State == HandshakeState.JoiningLoad)
		{
			CheckArrived();
		}
		if (_panel != null && JoiningIndeterminate)
		{
			Pulse();
		}
	}

	private static void Pulse()
	{
		if (_bar != null && _bar.Indeterminate)
		{
			_pulse += Time.unscaledDeltaTime * 0.55f;
			_bar.SetOffset(Mathf.SmoothStep(0f, 1f, Mathf.PingPong(_pulse, 1f)));
		}
	}

	private static void UpdateSave()
	{
		if (!_saveReceiving)
		{
			if (SaveHandoff.Receiving)
			{
				_saveReceiving = true;
				ResetSampling();
				Build();
			}
		}
		else if (!(_progressLeft == null))
		{
			long receivedBytes = SaveHandoff.ReceivedBytes;
			if (receivedBytes != _lastBytes)
			{
				_lastBytes = receivedBytes;
				long incomingBytes = SaveHandoff.IncomingBytes;
				float num = ((incomingBytes > 0) ? Mathf.Clamp01((float)receivedBytes / (float)incomingBytes) : 0f);
				_bar.Value = num;
				SetText(_progressLeft, ProgressLine(num, receivedBytes, incomingBytes, ""));
			}
		}
	}

	private static void CheckArrived()
	{
		if (SceneManager.GetActiveScene().name != "Base Biome 1")
		{
			_arrivedAt = 0f;
		}
		else if (_arrivedAt <= 0f)
		{
			_arrivedAt = Time.realtimeSinceStartup;
		}
		else if (Time.realtimeSinceStartup - _arrivedAt >= 2f)
		{
			Hide();
		}
	}

	private static void Download()
	{
		if (State == HandshakeState.DownloadsRequired)
		{
			Action onDownload = _onDownload;
			_onDownload = null;
			onDownload?.Invoke();
			if (Showing && State == HandshakeState.DownloadsRequired)
			{
				_downloadStarted = Time.realtimeSinceStartup;
				Samples.Clear();
				_rateText = "";
				_nextSample = 0f;
				Show(HandshakeState.Downloading);
			}
		}
	}

	private static void Cancel()
	{
		Action onCancel = _onCancel;
		Hide();
		onCancel?.Invoke();
	}

	private static void Restart()
	{
		MpLog.Info("quitting so the downloaded content loads on the next start");
		Application.Quit();
	}

	private static void EnsureLayer()
	{
		if (_layer == null)
		{
			_layer = ModCanvas.CreateLayer("HandshakePanel", 50, interactive: true);
			_layer.gameObject.AddComponent<HandshakePanelDriver>();
			Ui.Stretch(Ui.Solid(_layer, "Dim", Palette.Dim, null, raycast: true).rectTransform);
		}
		if (!_layer.gameObject.activeSelf)
		{
			_layer.gameObject.SetActive(value: true);
		}
	}

	private static void Build()
	{
		EnsureLayer();
		if (_panel != null)
		{
			UnityEngine.Object.Destroy(_panel.gameObject);
		}
		ClearRefs();
		Plate plate = Plate.Create(_layer, "Panel", Palette.Plate, 14, raycast: true, Elevation.High, clip: false, edge: true);
		_panel = plate.Rect;
		_body = plate.Content;
		if (IsMessage)
		{
			BuildMessage();
			return;
		}
		Ui.Place(_panel, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1240f, 200f));
		float y = BuildHeader();
		y = BuildSummary(y);
		if (InJoining)
		{
			y = BuildJoiningProgress(y);
			y = BuildSteps(y);
		}
		else if (State == HandshakeState.Downloading)
		{
			y = BuildProgress(y);
		}
		else
		{
			float num = y + 76f + 34f + 8f;
			int value = Mathf.FloorToInt((760f - num - 32f) / 34f);
			y = ((State == HandshakeState.ModMismatch) ? BuildMods(y, Mathf.Clamp(value, 3, 8)) : BuildContent(y, Mathf.Clamp(value, 3, 6)));
		}
		y = BuildFooter(y);
		_panel.sizeDelta = new Vector2(1240f, y);
		HandshakeState state = State;
		if ((state == HandshakeState.Downloading || state == HandshakeState.JoiningContent) ? true : false)
		{
			UpdateDownload(force: true);
		}
		else if (State == HandshakeState.JoiningSave && _saveReceiving)
		{
			UpdateSave();
		}
	}

	private static float BuildMessageIcon(Tone tone, string icon, float y)
	{
		Plate plate = Plate.Create(_body, "Icon", Palette.FillOf(tone), 32);
		Ui.Place(plate.Rect, new Vector2(0.5f, 1f), new Vector2(0f, 0f - y), new Vector2(64f, 64f));
		TextMeshProUGUI textMeshProUGUI = Ui.Text(plate.Rect, "Mark", icon, 30f, Palette.StatusOf(tone), TextAlignmentOptions.Center);
		textMeshProUGUI.fontStyle = FontStyles.Bold;
		textMeshProUGUI.overflowMode = TextOverflowModes.Overflow;
		Ui.Stretch(textMeshProUGUI.rectTransform);
		return y + 64f + 16f;
	}

	private static void BuildEnded()
	{
		float num = BuildMessageIcon(_end.Tone, _end.Icon, 40f);
		Ui.Place(Pill.Create(_body, "Pill", _end.Tone, _end.Pill).Rect, new Vector2(0.5f, 1f), new Vector2(0f, 0f - num));
		num += 46f;
		TextMeshProUGUI textMeshProUGUI = Ui.Heading(_body, "Title", _end.Headline, 28f, Palette.Heading, TextAlignmentOptions.Top);
		textMeshProUGUI.enableWordWrapping = true;
		textMeshProUGUI.overflowMode = TextOverflowModes.Overflow;
		float num2 = Mathf.Ceil(Ui.MeasureHeight(textMeshProUGUI, _end.Headline, 524f));
		Ui.Place(textMeshProUGUI.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, 0f - num), new Vector2(524f, num2));
		num += num2 + 10f;
		float num3 = Mathf.Min(524f, 460f);
		if (!string.IsNullOrEmpty(_end.Small))
		{
			TextMeshProUGUI textMeshProUGUI2 = Ui.Text(_body, "Text", _end.Small, 18f, Palette.TextSoft, TextAlignmentOptions.Top, wrap: true);
			float num4 = Mathf.Ceil(Ui.MeasureHeight(textMeshProUGUI2, _end.Small, num3));
			Ui.Place(textMeshProUGUI2.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, 0f - num), new Vector2(num3, num4));
			num += num4 + 12f;
		}
		if (!string.IsNullOrEmpty(_end.Raw))
		{
			TextMeshProUGUI textMeshProUGUI3 = Ui.Text(_body, "Raw", _end.Raw, 13.5f, Palette.Faint, TextAlignmentOptions.Top, wrap: true);
			float num5 = Mathf.Ceil(Ui.MeasureHeight(textMeshProUGUI3, _end.Raw, 524f));
			Ui.Place(textMeshProUGUI3.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, 0f - num), new Vector2(524f, num5));
			num += num5 + 12f;
		}
		num += 16f;
		RectTransform rectTransform = Ui.Node(_body, "Buttons");
		Ui.Place(rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, 0f - num));
		Ui.HStack(rectTransform, 12f, TextAnchor.MiddleCenter);
		ContentSizeFitter contentSizeFitter = rectTransform.gameObject.AddComponent<ContentSizeFitter>();
		contentSizeFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
		contentSizeFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
		if (_end.CanRejoin && MpSession.HasLobby)
		{
			_copyButton = ModButton.Create(rectTransform, "Copy", CopyLabel, ButtonStyle.Secondary, CopyReport);
			ModButton.Create(rectTransform, "Close", Lang.Get("MP/Common/Close"), ButtonStyle.Secondary, Hide);
			ModButton.Create(rectTransform, "JoinAgain", Lang.Get("MP/End/JoinAgain"), ButtonStyle.Primary, JoinAgain);
		}
		else
		{
			ModButton.Create(rectTransform, "Ok", Lang.Get("MP/End/Ok"), ButtonStyle.Primary, Hide);
		}
		num += 72f;
		Ui.Place(_panel, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(620f, num));
	}

	private static void JoinAgain()
	{
		Hide();
		MpSession.Rejoin();
	}

	private static void BuildMessage()
	{
		if (State == HandshakeState.Ended)
		{
			BuildEnded();
			return;
		}
		(Tone tone, string icon, string title, string text) tuple = Message();
		Tone item = tuple.tone;
		string item2 = tuple.icon;
		string item3 = tuple.title;
		string item4 = tuple.text;
		float num = BuildMessageIcon(item, item2, 40f);
		TextMeshProUGUI textMeshProUGUI = Ui.Heading(_body, "Title", item3, 28f, Palette.Heading, TextAlignmentOptions.Top);
		float num2 = Mathf.Ceil(Ui.MeasureHeight(textMeshProUGUI, item3, 524f));
		Ui.Place(textMeshProUGUI.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, 0f - num), new Vector2(524f, num2));
		num += num2 + 10f;
		TextMeshProUGUI textMeshProUGUI2 = Ui.Text(_body, "Text", item4, 18f, Palette.TextSoft, TextAlignmentOptions.Top, wrap: true, rich: true);
		float num3 = Mathf.Min(524f, 460f);
		float num4 = Mathf.Ceil(Ui.MeasureHeight(textMeshProUGUI2, item4, num3));
		Ui.Place(textMeshProUGUI2.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, 0f - num), new Vector2(num3, num4));
		num += num4 + 28f;
		RectTransform rectTransform = Ui.Node(_body, "Buttons");
		Ui.Place(rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, 0f - num));
		Ui.HStack(rectTransform, 12f, TextAnchor.MiddleCenter);
		ContentSizeFitter contentSizeFitter = rectTransform.gameObject.AddComponent<ContentSizeFitter>();
		contentSizeFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
		contentSizeFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
		ModButton.Create(rectTransform, "Close", Lang.Get("MP/Common/Close"), ButtonStyle.Secondary, Hide);
		if (State == HandshakeState.RestartRequired)
		{
			ModButton.Create(rectTransform, "Exit", Lang.Get("MP/Join/ExitGame"), ButtonStyle.Primary, Restart);
		}
		else if (State == HandshakeState.DownloadIncomplete && MpSession.HasLobby)
		{
			ModButton.Create(rectTransform, "JoinAgain", Lang.Get("MP/End/JoinAgain"), ButtonStyle.Primary, JoinAgain);
		}
		num += 58f;
		_copy = TextLink.Create(_body, "Copy", CopyLabel, CopyReport);
		Ui.Place(_copy.Rect, new Vector2(0.5f, 1f), new Vector2(0f, 0f - num));
		num += 52f;
		Ui.Place(_panel, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(620f, num));
	}

	private static (Tone tone, string icon, string title, string text) Message()
	{
		return State switch
		{
			HandshakeState.VersionMismatch => (tone: Tone.Bad, icon: "!", title: Lang.Get("MP/Join/Versions/Title"), text: VersionLine()), 
			HandshakeState.MissingContentMods => (tone: Tone.Bad, icon: "!", title: Lang.Get("MP/Join/MissingMod/Title"), text: MissingModLine()), 
			HandshakeState.InstallMod => (tone: Tone.Bad, icon: "!", title: Lang.Get("MP/Join/MissingMod/Title"), text: InstallLine()), 
			HandshakeState.DownloadIncomplete => (tone: Tone.Warn, icon: "!", title: Lang.Get("MP/Join/Incomplete/Title"), text: Lang.Count("MP/Join/Incomplete/Text", _report?.Incomplete ?? 0, Ui.Escape(Host))), 
			_ => (tone: Tone.Ok, icon: OkMark, title: Lang.Get("MP/Join/Complete/Title"), text: Lang.Get("MP/Join/Complete/Text", Ui.Escape(Host))), 
		};
	}

	private static string VersionLine()
	{
		RejectInfo reject = _reject;
		string text;
		if (PluginDiffers)
		{
			text = Lang.Get("MP/Join/Versions/Mod", Ui.Escape(HostSubject), Strong(reject.HostPluginVersion), Strong(reject.PluginVersion));
			if (GameDiffers)
			{
				text = text + " " + Lang.Get("MP/Join/Versions/GameToo", Strong(reject.HostGameVersion), Strong(reject.GameVersion));
			}
		}
		else
		{
			if (!GameDiffers)
			{
				return Ui.Escape(reject?.Reason ?? Lang.Get("MP/Join/Versions/Fallback"));
			}
			text = Lang.Get("MP/Join/Versions/Game", Ui.Escape(HostSubject), Strong(reject.HostGameVersion), Strong(reject.GameVersion));
		}
		return text + " " + Lang.Get("MP/Join/Versions/Tail");
	}

	private static string MissingModLine()
	{
		List<ApiParity.MissingGroup> list = _reject?.MissingGroups ?? new List<ApiParity.MissingGroup>();
		if (list.Count == 0)
		{
			return Ui.Escape(_reject?.Reason ?? "");
		}
		List<string> list2 = (from g in list.Take(3)
			select Strong(string.IsNullOrEmpty(g.Name) ? (g.Guid ?? Lang.Get("MP/Join/MissingMod/Unknown")) : g.Name)).ToList();
		string text = ((list.Count > list2.Count) ? Lang.Get("MP/Common/AndMore", string.Join(", ", list2), list.Count - list2.Count) : JoinAnd(list2));
		return Lang.Get("MP/Join/MissingMod/Text", text, Ui.Escape(Host));
	}

	private static string InstallLine()
	{
		if (_tweakerMissing || _report == null)
		{
			return Lang.Get("MP/Join/MissingMod/Text", Strong("CultTweaker"), Ui.Escape(Host));
		}
		List<string> items = _report.InstallOwners.Select(Strong).ToList();
		return Lang.Get("MP/Join/MissingMod/Text", JoinAnd(items), Ui.Escape(Host));
	}

	private static string Strong(string text)
	{
		return Ui.Colour("<b>" + Ui.Escape(text) + "</b>", Palette.TextEmph);
	}

	private static float BuildHeader()
	{
		RectTransform rectTransform = Ui.Node(_body, "Header");
		Ui.Band(rectTransform, 0f, 66f);
		Ui.Backdrop(rectTransform, "Fill", Palette.HeadBg);
		Pill pill = Pill.Create(rectTransform, "Pill", Tone, PillText());
		Ui.Place(pill.Rect, new Vector2(1f, 0.5f), new Vector2(-22f, 0f));
		string text = (string.IsNullOrEmpty(_host) ? Lang.Get("MP/Join/TheHost") : Ui.Colour(Ui.Escape(_host), Palette.Accent));
		TextMeshProUGUI textMeshProUGUI = Ui.Heading(rectTransform, "Title", Lang.Get("MP/Join/Title", text), 28f, Palette.Heading);
		textMeshProUGUI.richText = true;
		Ui.TopLeft(textMeshProUGUI.rectTransform, 22f, 0f, 1196f - pill.Width - 16f, 66f);
		return 66f;
	}

	private static float BuildSummary(float y)
	{
		RectTransform rectTransform = Ui.Node(_body, "Summary");
		Plate plate = Plate.Create(rectTransform, "Card", Palette.SummaryOf(Tone), 10);
		(string headline, string small) tuple = SummaryText();
		string item = tuple.headline;
		string item2 = tuple.small;
		TextMeshProUGUI textMeshProUGUI = Ui.Text(rectTransform, "Headline", item, 19f, Palette.Text, TextAlignmentOptions.TopLeft, wrap: true);
		float num = Mathf.Ceil(Ui.MeasureHeight(textMeshProUGUI, item, 1164f));
		Ui.TopLeft(textMeshProUGUI.rectTransform, 38f, 26f, 1164f, num);
		float num2 = 12f + num + 12f;
		if (!string.IsNullOrEmpty(item2))
		{
			TextMeshProUGUI textMeshProUGUI2 = Ui.Text(rectTransform, "Detail", item2, 16f, Palette.TextSoft, TextAlignmentOptions.TopLeft, wrap: true);
			float num3 = Mathf.Ceil(Ui.MeasureHeight(textMeshProUGUI2, item2, 1164f));
			Ui.TopLeft(textMeshProUGUI2.rectTransform, 38f, 26f + num + 2f, 1164f, num3);
			num2 += 2f + num3;
		}
		Ui.TopLeft(plate.Rect, 22f, 14f, 1196f, num2);
		float num4 = 14f + num2 + 6f;
		Ui.Band(rectTransform, y, num4);
		return y + num4;
	}

	private static (string headline, string small) SummaryText()
	{
		switch (State)
		{
		case HandshakeState.ModMismatch:
			return (headline: Lang.Get("MP/Join/ModMismatch/Headline"), small: ModCounts());
		case HandshakeState.DownloadsRequired:
		{
			ContentReport report = _report;
			string text = Lang.Get("MP/Join/Downloads/Size", Lang.Count("MP/Common/Items", report.ItemsAffected), Lang.Count("MP/Common/Files", report.FilesMissing), Mb(report.BytesMissing));
			if (report.RestartNeeded)
			{
				text = text + " " + Lang.Get("MP/Join/Downloads/Restart");
			}
			return (headline: Lang.Get("MP/Join/Downloads/Headline", Ui.Escape(HostSubject)), small: text);
		}
		case HandshakeState.Downloading:
			return (headline: Lang.Get("MP/Join/Downloading/Headline", Ui.Escape(Host)), small: null);
		default:
			return (headline: Headline(), small: null);
		}
	}

	private static string ModCounts()
	{
		List<ModParity.Row> source = _reject?.ModRows ?? new List<ModParity.Row>();
		List<string> list = new List<string>();
		int num = Enumerable.Count(source, (ModParity.Row r) => r.Status == ModParity.ModStatus.Differs);
		int num2 = Enumerable.Count(source, (ModParity.Row r) => r.Status == ModParity.ModStatus.MissingHere);
		int num3 = Enumerable.Count(source, (ModParity.Row r) => r.Status == ModParity.ModStatus.MissingOnHost);
		if (num > 0)
		{
			list.Add(Lang.Count("MP/Join/ModMismatch/Differs", num));
		}
		if (num2 > 0)
		{
			list.Add(Lang.Get("MP/Join/ModMismatch/MissingHere", num2));
		}
		if (num3 > 0)
		{
			list.Add(Lang.Get("MP/Join/ModMismatch/MissingOnHost", num3));
		}
		if (list.Count != 0)
		{
			return string.Join(", ", list) + ".";
		}
		return null;
	}

	private static float BuildJoiningProgress(float y)
	{
		RectTransform rectTransform = Ui.Node(_body, "Progress");
		bool joiningHasLine = JoiningHasLine;
		float num = (joiningHasLine ? 62f : 30f);
		Ui.Band(rectTransform, y, num);
		if (joiningHasLine)
		{
			_progressLeft = Ui.Text(rectTransform, "Line", "", 16f, Palette.Text, TextAlignmentOptions.BottomLeft, wrap: false, rich: true);
			Ui.TopLeft(_progressLeft.rectTransform, 22f, 4f, 924f, 26f);
			_progressRight = Ui.Text(rectTransform, "Rate", "", 16f, Palette.Muted, TextAlignmentOptions.BottomRight);
			Ui.TopLeft(_progressRight.rectTransform, 958f, 4f, 260f, 26f);
		}
		_bar = ProgressBar.Create(rectTransform, "Bar", (State == HandshakeState.JoiningLoad) ? Palette.Ok : Palette.Accent);
		Ui.TopLeft(_bar.Rect, 22f, joiningHasLine ? 40f : 6f, 1196f, 8f);
		if (JoiningIndeterminate)
		{
			_bar.MakeIndeterminate(0.26f);
		}
		else if (State == HandshakeState.JoiningLoad)
		{
			_bar.Value = 1f;
			_progressLeft.text = Ui.Size(Ui.Colour("100%", Palette.Ok), 20f) + "<space=12>" + Lang.Get("MP/Join/Joining/Received");
		}
		return y + num;
	}

	private static float BuildSteps(float y)
	{
		RectTransform rectTransform = Ui.Node(_body, "Steps");
		Ui.TopLeft(rectTransform, 22f, y, 1196f, 42f);
		int stepIndex = StepIndex;
		string[] array = new string[3]
		{
			Lang.Get("MP/Join/Step/World"),
			Lang.Get("MP/Join/Step/Save", Ui.Escape(Host)),
			Lang.Get("MP/Join/Step/Load")
		};
		float num = 0f;
		for (int i = 0; i < array.Length; i++)
		{
			if (i > 0)
			{
				Ui.TopLeft(Ui.Solid(rectTransform, "Separator", Palette.Rule).rectTransform, num + 14f, 20f, 80f, 2f);
				num += 108f;
			}
			num = BuildStep(rectTransform, num, i, stepIndex, array[i]);
		}
		return y + 42f;
	}

	private static float BuildStep(RectTransform parent, float x, int index, int current, string label)
	{
		bool flag = index < current;
		Color colour;
		if (flag)
		{
			colour = Palette.Ok;
		}
		else
		{
			colour = ((index == current) ? Palette.AccentLight : Palette.WithAlpha(Palette.TextSoft, 0.7f));
		}
		Color fill;
		if (flag)
		{
			fill = Palette.StepDoneBg;
		}
		else
		{
			fill = ((index == current) ? Palette.AccentSoft : Palette.StepBg);
		}
		Plate plate = Plate.Create(parent, "Number", fill, 11);
		Ui.TopLeft(plate.Rect, x, 10f, 22f, 22f);
		TextMeshProUGUI textMeshProUGUI = Ui.Text(plate.Rect, "Label", flag ? OkMark : (index + 1).ToString(CultureInfo.InvariantCulture), 12f, colour, TextAlignmentOptions.Center);
		textMeshProUGUI.overflowMode = TextOverflowModes.Overflow;
		Ui.Stretch(textMeshProUGUI.rectTransform);
		TextMeshProUGUI textMeshProUGUI2 = Ui.Text(parent, "Step", label, 15f, colour);
		float num = Mathf.Ceil(Ui.Measure(textMeshProUGUI2, label).x) + 2f;
		Ui.TopLeft(textMeshProUGUI2.rectTransform, x + 22f + 8f, 0f, num, 42f);
		return x + 22f + 8f + num;
	}

	private static float BuildProgress(float y)
	{
		RectTransform rectTransform = Ui.Node(_body, "Progress");
		Ui.Band(rectTransform, y, 62f);
		_progressLeft = Ui.Text(rectTransform, "Line", "", 16f, Palette.Text, TextAlignmentOptions.BottomLeft, wrap: false, rich: true);
		Ui.TopLeft(_progressLeft.rectTransform, 22f, 4f, 924f, 26f);
		_progressRight = Ui.Text(rectTransform, "Rate", "", 16f, Palette.Muted, TextAlignmentOptions.BottomRight);
		Ui.TopLeft(_progressRight.rectTransform, 958f, 4f, 260f, 26f);
		_bar = ProgressBar.Create(rectTransform, "Bar", Palette.Accent);
		Ui.TopLeft(_bar.Rect, 22f, 40f, 1196f, 8f);
		return y + 62f;
	}

	private static float BuildSectionTitle(float y, string title, string count)
	{
		TextMeshProUGUI textMeshProUGUI = Ui.Heading(_body, "SectionTitle", SectionText(title, count), 19f, Palette.Heading);
		textMeshProUGUI.richText = true;
		Ui.TopLeft(textMeshProUGUI.rectTransform, 22f, y, 1196f, 34f);
		return y + 34f;
	}

	private static string SectionText(string title, string count)
	{
		if (!string.IsNullOrEmpty(count))
		{
			return title + "  " + Ui.Size(Ui.Colour(count, Palette.Muted), 14f);
		}
		return title;
	}

	private static float BuildMods(float y, int maxRows)
	{
		List<ModParity.Row> list = (_reject?.ModRows ?? new List<ModParity.Row>()).Where((ModParity.Row r) => r.IsProblem).ToList();
		float y2 = y;
		y += 34f;
		RectTransform rectTransform = Ui.Node(_body, "ModsTable");
		Ui.TopLeft(rectTransform, 22f, y, 1196f, 0f);
		Table table = Table.Create(rectTransform, "Table", 1196f, ModColumns, maxRows);
		table.SetAccent(Palette.AccentOf(Tone));
		table.SetRows(list.Select(ModRow).ToList(), (list.Count == 0) ? Lang.Get("MP/Join/Mods/Unseen") : null);
		string text = Lang.Count("MP/Join/Mods/Problems", list.Count);
		if (table.Scrolling)
		{
			text = text + " " + Lang.Get("MP/Join/ScrollForMore");
		}
		BuildSectionTitle(y2, Lang.Get("MP/Join/Mods/Title"), text);
		return y + table.Height + 8f;
	}

	private static float BuildContent(float y, int maxRows)
	{
		List<ContentRow> source = ((_report == null) ? new List<ContentRow>() : _report.Rows.Where((ContentRow r) => !r.IsWorld && r.Status == ContentRowStatus.Download).ToList());
		float y2 = y;
		y += 34f;
		RectTransform rectTransform = Ui.Node(_body, "ContentTable");
		Ui.TopLeft(rectTransform, 22f, y, 1196f, 0f);
		Table table = Table.Create(rectTransform, "Table", 1196f, DownloadColumns, maxRows);
		table.SetAccent(Palette.AccentOf(Tone));
		table.SetRows(source.Select(DownloadRow).ToList());
		string text = Lang.Get("MP/Join/Content/ToDownload", _report?.ItemsAffected ?? 0);
		if (table.Scrolling)
		{
			text = text + " " + Lang.Get("MP/Join/ScrollForMore");
		}
		BuildSectionTitle(y2, Lang.Get("MP/Join/Content/Title"), text);
		return y + table.Height + 8f;
	}

	private static TableRow DownloadRow(ContentRow row)
	{
		return new TableRow(RowStyle.Action, new string[3]
		{
			FolderCell(row),
			Mb(row.MissingBytes),
			Lang.Get("MP/Join/Content/Download", Lang.Count("MP/Common/Items", row.MissingItems)) + (row.NeedsRestart ? (" " + Lang.Get("MP/Join/Content/NeedsRestart")) : "")
		});
	}

	private static float BuildFooter(float y)
	{
		RectTransform rectTransform = Ui.Node(_body, "Footer");
		Ui.Band(rectTransform, y, 76f);
		Ui.Backdrop(rectTransform, "Fill", Palette.FootBg);
		_copy = TextLink.Create(rectTransform, "Copy", CopyLabel, CopyReport);
		_copy.Label.alignment = TextAlignmentOptions.MidlineLeft;
		Ui.Place(_copy.Rect, new Vector2(0f, 1f), new Vector2(22f, -24f));
		RectTransform rectTransform2 = Ui.Node(rectTransform, "Buttons");
		Ui.Place(rectTransform2, new Vector2(1f, 1f), new Vector2(-22f, -14f));
		Ui.HStack(rectTransform2, 12f, TextAnchor.MiddleRight);
		ContentSizeFitter contentSizeFitter = rectTransform2.gameObject.AddComponent<ContentSizeFitter>();
		contentSizeFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
		contentSizeFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
		switch (State)
		{
		case HandshakeState.JoiningLoad:
			ModButton.Create(rectTransform2, "Cancel", Lang.Get("MP/Common/Cancel"), ButtonStyle.Secondary, null).Interactable = false;
			break;
		case HandshakeState.DownloadsRequired:
			ModButton.Create(rectTransform2, "Cancel", Lang.Get("MP/Common/Cancel"), ButtonStyle.Secondary, Cancel);
			ModButton.Create(rectTransform2, "Download", Lang.Get("MP/Join/DownloadButton", Mb(_report?.BytesMissing ?? 0)), ButtonStyle.Primary, Download);
			break;
		case HandshakeState.ModMismatch:
			ModButton.Create(rectTransform2, "Close", Lang.Get("MP/Common/Close"), ButtonStyle.Primary, Hide);
			break;
		default:
			ModButton.Create(rectTransform2, "Cancel", Lang.Get("MP/Common/Cancel"), ButtonStyle.Secondary, Cancel);
			break;
		}
		return y + 76f;
	}

	private static void UpdateDownload(bool force)
	{
		if (_progressLeft == null)
		{
			return;
		}
		long totalReceived = FileTransfer.TotalReceived;
		long totalToReceive = FileTransfer.TotalToReceive;
		int filesReceived = FileTransfer.FilesReceived;
		string text = FileTransfer.CurrentFile ?? "";
		float realtimeSinceStartup = Time.realtimeSinceStartup;
		bool flag = force;
		if (force || text != _lastFile)
		{
			_lastFile = text;
			if (text.Length > 0)
			{
				_report?.MarkInFlight(text);
			}
			flag = true;
		}
		if (force || filesReceived != _lastFiles)
		{
			_lastFiles = filesReceived;
			flag = true;
		}
		bool flag2 = false;
		if (force || realtimeSinceStartup >= _nextSample)
		{
			_nextSample = realtimeSinceStartup + 0.5f;
			Samples.Enqueue(new KeyValuePair<float, long>(realtimeSinceStartup, totalReceived));
			while (Samples.Count > 2 && realtimeSinceStartup - Samples.Peek().Key > 4f)
			{
				Samples.Dequeue();
			}
			string text2 = RateText(totalReceived, totalToReceive, realtimeSinceStartup);
			if (text2 != _rateText)
			{
				_rateText = text2;
				flag2 = true;
			}
		}
		if ((force | flag | flag2) || totalReceived != _lastBytes)
		{
			_lastBytes = totalReceived;
			float num = ((totalToReceive > 0) ? Mathf.Clamp01((float)totalReceived / (float)totalToReceive) : 0f);
			_bar.Value = num;
			SetText(_progressLeft, ProgressLine(num, totalReceived, totalToReceive, Lang.Get("MP/Join/Progress/Files", filesReceived, FilesExpected)));
			SetText(_progressRight, _rateText);
		}
	}

	private static string RateText(long bytes, long total, float now)
	{
		if (Samples.Count < 2)
		{
			return "";
		}
		KeyValuePair<float, long> keyValuePair = Samples.Peek();
		float num = now - keyValuePair.Key;
		if (num < 1f)
		{
			return "";
		}
		float num2 = (float)(bytes - keyValuePair.Value) / num;
		if (num2 <= 0f)
		{
			return "";
		}
		float seconds = Mathf.Max(0f, (float)(total - bytes) / num2);
		return Lang.Get("MP/Join/Progress/Left", Rate(num2), Duration(seconds));
	}

	private static void SetText(TMP_Text label, string text)
	{
		if (label != null && label.text != text)
		{
			label.text = text;
		}
	}

	private static string ProgressLine(float fraction, long bytes, long total, string trailer)
	{
		string text = Ui.Size(Ui.Colour($"{Mathf.FloorToInt(fraction * 100f)}%", Palette.AccentLight), 20f) + "<space=12>" + Lang.Get("MP/Join/Progress/Of", MbNumber(bytes), Mb(total));
		if (!string.IsNullOrEmpty(trailer))
		{
			text = text + "<space=12>" + Ui.Colour("·", Palette.Muted) + "<space=12>" + Ui.Colour(trailer, Palette.WithAlpha(Palette.Text, 0.7f));
		}
		return text;
	}

	private static string PillText()
	{
		switch (State)
		{
		case HandshakeState.VersionMismatch:
			return RejectInfo.PillText(RejectKind.Version);
		case HandshakeState.ModMismatch:
			return RejectInfo.PillText(RejectKind.Mods);
		case HandshakeState.MissingContentMods:
			return RejectInfo.PillText(RejectKind.ApiKeys);
		case HandshakeState.InstallMod:
			return Lang.Get("MP/Join/Pill/InstallMod");
		case HandshakeState.DownloadsRequired:
			return Lang.Get("MP/Join/Pill/DownloadsRequired");
		case HandshakeState.Downloading:
			return Lang.Get("MP/Join/Pill/Downloading");
		case HandshakeState.DownloadIncomplete:
			return Lang.Get("MP/Join/Pill/DownloadIncomplete");
		case HandshakeState.Ended:
			return _end?.Pill ?? "";
		case HandshakeState.JoiningManifest:
		case HandshakeState.JoiningContent:
		case HandshakeState.JoiningSave:
			return Lang.Get("MP/Join/Pill/Joining");
		case HandshakeState.JoiningLoad:
			return Lang.Get("MP/Join/Pill/Loading");
		default:
			return Lang.Get("MP/Join/Pill/RestartRequired");
		}
	}

	private static string Headline()
	{
		switch (State)
		{
		case HandshakeState.VersionMismatch:
			return "Unable to connect. Both players need the same COTL MP Steam and game version.";
		case HandshakeState.ModMismatch:
			return "Unable to connect. Both players need the same mods and the same builds of them.";
		case HandshakeState.MissingContentMods:
			return "Unable to connect. The host has content from a mod you do not have.";
		case HandshakeState.InstallMod:
			if (!_tweakerMissing)
			{
				return "Unable to connect. The host uses CultTweaker content that ships with another mod, which is never downloaded.";
			}
			return "Unable to connect. The host uses CultTweaker content, and CultTweaker is not installed here.";
		case HandshakeState.DownloadsRequired:
			return Ui.Escape(HostSubject) + " uses CultTweaker content you do not have. Download it into your CultTweaker folder to join.";
		case HandshakeState.Downloading:
			return $"Downloading {FilesExpected} files from {Ui.Escape(Host)}. Keep the game open.";
		case HandshakeState.DownloadIncomplete:
			return "Download incomplete. Join " + Ui.Escape(Host) + " again to retry.";
		case HandshakeState.JoiningManifest:
			return Lang.Get("MP/Join/Joining/Manifest", Ui.Escape(Host));
		case HandshakeState.JoiningContent:
			return Lang.Get("MP/Join/Joining/Content", Ui.Escape(Host));
		case HandshakeState.JoiningSave:
			return Lang.Get("MP/Join/Joining/Save", Ui.Escape(Host));
		case HandshakeState.JoiningLoad:
			return Lang.Get("MP/Join/Joining/Load", Ui.Escape(Host));
		case HandshakeState.Ended:
			return _end?.Headline ?? "";
		default:
			return "Download complete. Restart the game, then join " + Ui.Escape(Host) + " again. This is not an error.";
		}
	}

	private static string Detail()
	{
		switch (State)
		{
		case HandshakeState.VersionMismatch:
			return VersionDetail();
		case HandshakeState.ModMismatch:
			return ModDetail();
		case HandshakeState.MissingContentMods:
			return MissingKeysDetail();
		case HandshakeState.InstallMod:
			return InstallDetail();
		case HandshakeState.DownloadsRequired:
		{
			ContentReport report2 = _report;
			return string.Concat(Plural(report2.ItemsAffected, "item", "items") + ", " + Plural(report2.FilesMissing, "file", "files") + ", " + Mb(report2.BytesMissing) + ".", report2.RestartNeeded ? " Some of it only loads at startup, so you will be asked to restart once the download finishes." : " It all loads live, so the join carries on once the download finishes.");
		}
		case HandshakeState.Downloading:
			return DownloadingDetail(FileTransfer.FilesReceived);
		case HandshakeState.JoiningManifest:
			return "Comparing the host's CultTweaker content with yours.";
		case HandshakeState.JoiningContent:
			return FetchingDetail(FileTransfer.FilesReceived);
		case HandshakeState.JoiningSave:
			return "Host's world fetched. Your own save is untouched; the host's save is used for this session only.";
		case HandshakeState.JoiningLoad:
			return "The panel closes when you arrive.";
		case HandshakeState.Ended:
			return _end?.Small ?? "";
		case HandshakeState.DownloadIncomplete:
		{
			ContentReport report3 = _report;
			return string.Format("{0} arrived short and {1} discarded; {2} of {3} arrived. Files that did arrive are kept and will not be asked for again.", Plural(report3.Incomplete, "file", "files"), (report3.Incomplete == 1) ? "was" : "were", report3.FilesReceived, report3.FilesExpected);
		}
		default:
		{
			ContentReport report = _report;
			List<string> list = report.RestartFolders.Select(Ui.Escape).ToList();
			string text = ((list.Count == 0) ? "" : (" " + JoinAnd(list) + " only " + ((list.Count == 1) ? "loads" : "load") + " at startup."));
			return Plural(report.FilesReceived, "file", "files") + ", " + Mb(report.BytesReceived) + " received." + text + " " + Ui.Escape(HostSubject) + " has been told you are restarting.";
		}
		}
	}

	private static string LiveDetail(int files)
	{
		if (State != HandshakeState.JoiningContent)
		{
			return DownloadingDetail(files);
		}
		return FetchingDetail(files);
	}

	private static string FetchingDetail(int files)
	{
		return $"Host's world {files} of {FilesExpected} files, then the save. Nothing here needs a restart.";
	}

	private static string DownloadingDetail(int files)
	{
		string text = $"{files} of {FilesExpected} files done.";
		if (_report == null || !_report.RestartNeeded)
		{
			return text;
		}
		List<string> list = _report.RestartFolders.Select(Ui.Escape).ToList();
		if (list.Count == 0)
		{
			return text + " A restart will be needed when this finishes.";
		}
		return text + " A restart will be needed when this finishes, because " + JoinAnd(list) + " only " + ((list.Count == 1) ? "loads" : "load") + " at startup.";
	}

	private static string VersionDetail()
	{
		RejectInfo reject = _reject;
		List<string> list = new List<string>();
		if (PluginDiffers)
		{
			list.Add($"You run COTL MP Steam {Ui.Escape(reject.PluginVersion)} (protocol {reject.ProtocolVersion}), the host runs {Ui.Escape(reject.HostPluginVersion)} (protocol {reject.HostProtocol}). Update the mod and join again.");
		}
		if (GameDiffers)
		{
			list.Add("You run game version " + Ui.Escape(reject.GameVersion) + ", the host runs " + Ui.Escape(reject.HostGameVersion) + ". Update the game and join again.");
		}
		if (list.Count == 0)
		{
			list.Add(Ui.Escape(reject?.Reason ?? ""));
		}
		return string.Join(" ", list);
	}

	private static string ModDetail()
	{
		List<ModParity.Row> source = _reject?.ModRows ?? new List<ModParity.Row>();
		int num = Enumerable.Count(source, (ModParity.Row r) => r.Status == ModParity.ModStatus.Differs);
		int num2 = Enumerable.Count(source, (ModParity.Row r) => r.Status == ModParity.ModStatus.MissingHere);
		int num3 = Enumerable.Count(source, (ModParity.Row r) => r.Status == ModParity.ModStatus.MissingOnHost);
		List<string> list = new List<string>();
		if (num > 0)
		{
			list.Add((num == 1) ? "1 mod differs" : $"{num} mods differ");
		}
		if (num2 > 0)
		{
			list.Add(Are(num2, list.Count == 0) + " missing here");
		}
		if (num3 > 0)
		{
			list.Add(Are(num3, list.Count == 0) + " missing on the host");
		}
		if (list.Count == 0)
		{
			return "The host reported a mod difference that this side cannot see. Copy the report to the host.";
		}
		string text = ((num + num2 + num3 > 8) ? " Fix the red rows and join again, or copy the report to the host." : " Fix the red rows and join again.");
		return string.Join(", ", list) + "." + text;
	}

	private static string Are(int count, bool noun)
	{
		if (!noun)
		{
			if (count != 1)
			{
				return $"{count} are";
			}
			return "1 is";
		}
		if (count != 1)
		{
			return $"{count} mods are";
		}
		return "1 mod is";
	}

	private static string MissingKeysDetail()
	{
		List<ApiParity.MissingGroup> list = _reject?.MissingGroups ?? new List<ApiParity.MissingGroup>();
		if (list.Count == 0)
		{
			return Ui.Escape(_reject?.Reason ?? "");
		}
		List<string> list2 = list.Take(3).Select((ApiParity.MissingGroup g, int i) => ((i == 0) ? Plural(g.Count, "id", "ids") : g.Count.ToString(CultureInfo.InvariantCulture)) + " from " + GroupName(g)).ToList();
		string text = string.Join(", ", list2);
		if (list.Count > list2.Count)
		{
			text = text + " and " + Plural(list.Count - list2.Count, "more mod", "more mods");
		}
		int num = list.Sum((ApiParity.MissingGroup g) => g.Count);
		return text + " " + ((num == 1) ? "is" : "are") + " absent here. Install " + ((list.Count == 1) ? "it" : "them") + " and join again.";
	}

	private static string GroupName(ApiParity.MissingGroup group)
	{
		if (string.IsNullOrEmpty(group.Guid))
		{
			return "an unidentified mod";
		}
		if (string.IsNullOrEmpty(group.Name) || group.Name == group.Guid)
		{
			return Ui.Escape(group.Guid);
		}
		return Ui.Escape(group.Name) + " (" + Ui.Escape(group.Guid) + ")";
	}

	private static string InstallDetail()
	{
		if (_tweakerMissing || _report == null)
		{
			return "Install CultTweaker and join again.";
		}
		List<string> installItems = _report.InstallItems;
		List<string> list = installItems.Take(4).Select(Ui.Escape).ToList();
		string text = JoinAnd(list);
		if (installItems.Count > list.Count)
		{
			text = string.Join(", ", list) + $" and {installItems.Count - list.Count} more";
		}
		List<string> list2 = _report.InstallOwners.Select(Ui.Escape).ToList();
		string text2 = ((installItems.Count == 1) ? "comes" : "come");
		if (list2.Count == 1)
		{
			return text + " " + text2 + " from " + list2[0] + ". Install " + list2[0] + " and join again.";
		}
		return text + " " + text2 + " from " + JoinAnd(list2) + ". Install those mods and join again.";
	}

	private static IEnumerable<(string text, bool bad)> Chips()
	{
		string text = ((_reject != null) ? _reject.PluginVersion : Plugin.PluginVer);
		ushort num = _reject?.ProtocolVersion ?? Protocol.Version;
		string game = ((_reject != null) ? _reject.GameVersion : Application.version);
		if (PluginDiffers)
		{
			yield return (text: ChipText(false, "COTL MP Steam", $"yours {Ui.Escape(text)} (protocol {num}), host {Ui.Escape(_reject.HostPluginVersion)} (protocol {_reject.HostProtocol})"), bad: true);
		}
		else
		{
			yield return (text: ChipText(true, "COTL MP Steam", $"{Ui.Escape(text)} · protocol {num}"), bad: false);
		}
		if (GameDiffers)
		{
			yield return (text: ChipText(false, "Game", "yours " + Ui.Escape(game) + ", host " + Ui.Escape(_reject.HostGameVersion)), bad: true);
		}
		else
		{
			yield return (text: ChipText(true, "Game", Ui.Escape(game)), bad: false);
		}
		yield return (text: ChipText(true, "DLC", "mirrors the host for the session"), bad: false);
		if (IsReject)
		{
			if (State == HandshakeState.MissingContentMods)
			{
				int count = _reject.MissingKeys.Count;
				yield return (text: ChipText(false, "COTL_API content", Plural(count, "id", "ids") + " missing"), bad: true);
			}
			else
			{
				yield return (text: ChipText(null, "COTL_API content", $"{LocalApiIds()} ids here, not checked yet"), bad: false);
			}
		}
		else
		{
			yield return (text: ChipText(true, "Installed mods", $"{ModParity.Local().Count}, accepted by the host"), bad: false);
		}
	}

	private static string ChipText(bool? ok, string key, string value)
	{
		string text;
		if (ok == true)
		{
			text = Ui.Colour(OkMark, Palette.Ok);
		}
		else
		{
			text = ((ok != false) ? Ui.Colour("–", Palette.Muted) : Ui.Colour("×", Palette.Bad));
		}
		return text + "  " + Ui.Colour(key, Palette.Muted) + "  " + value;
	}

	private static int LocalApiIds()
	{
		try
		{
			return ApiParity.LiveTable().Count;
		}
		catch
		{
			return 0;
		}
	}

	private static TableRow ModRow(ModParity.Row row)
	{
		return new TableRow(row.IsProblem ? RowStyle.Problem : RowStyle.Match, new string[4]
		{
			"<b>" + Ui.Escape(row.Name ?? row.Guid) + "</b>",
			ModCell(row.Yours),
			ModCell(row.Host),
			ModStatusText(row)
		});
	}

	private static string ModCell(ModParity.ModEntry? entry)
	{
		if (!entry.HasValue)
		{
			return Ui.Colour(Lang.Get("MP/Join/Mods/NotInstalled"), Palette.Muted);
		}
		string text = ModParity.Short(entry.Value.Hash ?? "");
		string text2 = Ui.Escape(entry.Value.Version);
		if (text.Length != 0)
		{
			return text2 + " " + Ui.Size(Ui.Colour(Ui.Escape(text), Palette.Muted), 14f);
		}
		return text2;
	}

	private static string ModStatusText(ModParity.Row row)
	{
		return row.Status switch
		{
			ModParity.ModStatus.Differs => Lang.Get(row.SameVersion ? "MP/Join/Mods/DifferentBuildSameVersion" : "MP/Join/Mods/DifferentBuild"), 
			ModParity.ModStatus.MissingHere => Lang.Get("MP/Join/Mods/MissingHere"), 
			ModParity.ModStatus.MissingOnHost => Lang.Get("MP/Join/Mods/MissingOnHost"), 
			_ => Lang.Get("MP/Join/Mods/Match"), 
		};
	}

	private static TableRow ContentTableRow(ContentRow row)
	{
		(RowStyle, string) tuple = ContentStatus(row);
		RowStyle item = tuple.Item1;
		string item2 = tuple.Item2;
		string text;
		if (HasProgress)
		{
			text = ((row.Pending.Count <= 0) ? "0" : $"{row.Received} / {row.Pending.Count}");
		}
		else
		{
			text = row.Missing.ToString(CultureInfo.InvariantCulture);
		}
		return new TableRow(item, new string[6]
		{
			FolderCell(row),
			row.HostItems.ToString(CultureInfo.InvariantCulture),
			row.Files.ToString(CultureInfo.InvariantCulture),
			text,
			row.Loads,
			item2
		});
	}

	private static (RowStyle, string) ContentStatus(ContentRow row)
	{
		switch (row.Status)
		{
		case ContentRowStatus.Install:
			return (RowStyle.Problem, "Install " + Ui.Escape(row.Owner));
		case ContentRowStatus.Download:
			return (RowStyle.Action, "Download " + Plural(row.MissingItems, "item", "items") + " (" + Mb(row.MissingBytes) + ")");
		case ContentRowStatus.World:
			return (RowStyle.World, "Host's world, fetched every join");
		case ContentRowStatus.Match:
			return (RowStyle.Match, "Match");
		case ContentRowStatus.Waiting:
			if (!row.IsWorld)
			{
				return (RowStyle.Action, "Waiting (" + Mb(row.MissingBytes) + ")");
			}
			return (RowStyle.World, "Host's world, fetched every join");
		case ContentRowStatus.Downloading:
			if (!row.IsWorld)
			{
				return (RowStyle.Busy, "Downloading (" + MbNumber(row.ReceivedBytes) + " of " + Mb(row.MissingBytes) + ")");
			}
			return (RowStyle.World, "Host's world, fetched every join");
		case ContentRowStatus.Done:
			if (row.IsWorld)
			{
				return (RowStyle.Done, "Host's world, fetched every join");
			}
			if (State == HandshakeState.RestartRequired)
			{
				if (!row.NeedsRestart)
				{
					return (RowStyle.Done, "Done, loaded live (" + Mb(row.MissingBytes) + ")");
				}
				return (RowStyle.World, "Done, loads after restart (" + Mb(row.MissingBytes) + ")");
			}
			return (RowStyle.Done, "Done (" + Mb(row.MissingBytes) + ")");
		default:
			return (RowStyle.Problem, $"Incomplete ({row.Received} of {row.Pending.Count} files)");
		}
	}

	private static string FolderCell(ContentRow row)
	{
		string text = row.Folder ?? "";
		int num = text.IndexOf(" (", StringComparison.Ordinal);
		if (num > 0)
		{
			return Ui.Escape(text.Substring(0, num)) + " " + Ui.Colour(Ui.Escape(text.Substring(num + 1)), Palette.Muted);
		}
		if (!row.IsWorld && !row.IsBridge && row.Category == "PlayerSkins")
		{
			return Ui.Escape(text) + " " + Ui.Colour(Lang.Get("MP/Join/Content/HostWearing"), Palette.Muted);
		}
		return Ui.Escape(text);
	}

	private static string ContentCount()
	{
		if (_report == null)
		{
			return "";
		}
		int num = Enumerable.Count(_report.Rows, (ContentRow r) => r.Status == ContentRowStatus.Match);
		List<string> list = new List<string>();
		List<ContentRow> list2 = _report.Rows.Where((ContentRow r) => r.Pending.Count > 0).ToList();
		switch (State)
		{
		case HandshakeState.Downloading:
		{
			int num2 = Enumerable.Count(list2, (ContentRow r) => r.Status != ContentRowStatus.Done);
			int num3 = list2.Count - num2;
			if (num2 > 0)
			{
				list.Add(Plural(num2, "folder", "folders") + " downloading");
			}
			if (num3 > 0)
			{
				list.Add($"{num3} done");
			}
			break;
		}
		case HandshakeState.RestartRequired:
		{
			List<ContentRow> list3 = list2.Where((ContentRow r) => !r.IsWorld).ToList();
			int num4 = Enumerable.Count(list3, (ContentRow r) => r.NeedsRestart);
			list.Add(Plural(list3.Count, "folder", "folders") + " downloaded");
			if (num4 > 0)
			{
				list.Add(string.Format("{0} of them {1} a restart", num4, (num4 == 1) ? "needs" : "need"));
			}
			break;
		}
		case HandshakeState.DownloadIncomplete:
		{
			int num5 = Enumerable.Count(list2, (ContentRow r) => r.Status == ContentRowStatus.Incomplete);
			list.Add(Plural(list2.Count - num5, "folder", "folders") + " complete");
			if (num5 > 0)
			{
				list.Add($"{num5} incomplete");
			}
			break;
		}
		default:
		{
			if (_report.ItemsAffected > 0)
			{
				list.Add($"{_report.ItemsAffected} to download");
			}
			int count = _report.InstallItems.Count;
			if (count > 0)
			{
				list.Add(string.Format("{0} {1} another mod", count, (count == 1) ? "needs" : "need"));
			}
			break;
		}
		}
		if (num > 0)
		{
			list.Add(Plural(num, "folder", "folders") + " match" + ((num == 1) ? "es" : ""));
		}
		return string.Join(" · ", list);
	}

	private static void CopyReport()
	{
		string text;
		try
		{
			using (Lang.English())
			{
				text = BuildReport();
			}
		}
		catch (Exception ex)
		{
			MpLog.Error("could not build the handshake report: " + ex);
			return;
		}
		GUIUtility.systemCopyBuffer = text;
		MpLog.Info("handshake report copied to the clipboard:\n" + text);
		if (_copy != null || _copyButton != null)
		{
			_copy?.SetLabel(Lang.Get("MP/Join/Copied"));
			_copyButton?.SetLabel(Lang.Get("MP/Join/Copied"));
			_copiedUntil = Time.realtimeSinceStartup + 1.5f;
		}
	}

	private static string EndedReport()
	{
		SessionEnd sessionEnd = SessionEnd.Classify(_end.Reason, _end.WasHost, _end.Peer);
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.AppendLine("COTL MP Steam session report");
		stringBuilder.AppendLine(string.Format("COTL MP Steam {0} (protocol {1}), game {2}", Plugin.PluginVer, Protocol.Version, Application.version));
		stringBuilder.AppendLine("Status: " + (sessionEnd.Pill ?? "").ToUpperInvariant());
		stringBuilder.AppendLine(Plain(sessionEnd.Headline));
		if (!string.IsNullOrEmpty(sessionEnd.Small))
		{
			stringBuilder.AppendLine(Plain(sessionEnd.Small));
		}
		if (!string.IsNullOrEmpty(sessionEnd.Raw))
		{
			stringBuilder.AppendLine(sessionEnd.Raw);
		}
		stringBuilder.AppendLine("Reason: " + _end.Reason);
		return stringBuilder.ToString().TrimEnd();
	}

	private static string BuildReport()
	{
		if (State == HandshakeState.Ended && _end != null)
		{
			return EndedReport();
		}
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.AppendLine("COTL MP Steam join report");
		stringBuilder.AppendLine("Joining " + Plain(Host) + "'s lobby");
		stringBuilder.AppendLine("Status: " + PillText().ToUpperInvariant());
		stringBuilder.AppendLine(Plain(Headline()));
		HandshakeState state = State;
		bool flag = ((state == HandshakeState.Downloading || state == HandshakeState.JoiningContent) ? true : false);
		string rich = (flag ? LiveDetail(FileTransfer.FilesReceived) : Detail());
		stringBuilder.AppendLine(Plain(rich));
		if (_reject != null && _reject.Reason.Length > 0)
		{
			stringBuilder.AppendLine("Host's reason: " + _reject.Reason);
		}
		stringBuilder.AppendLine();
		string arg = ((_reject != null) ? _reject.PluginVersion : Plugin.PluginVer);
		ushort num = _reject?.ProtocolVersion ?? Protocol.Version;
		string arg2 = ((_reject != null) ? _reject.GameVersion : Application.version);
		stringBuilder.AppendLine($"Yours: COTL MP Steam {arg} (protocol {num}), game {arg2}");
		if (_reject != null && _reject.HostPluginVersion.Length > 0)
		{
			stringBuilder.AppendLine($"Host:  COTL MP Steam {_reject.HostPluginVersion} (protocol {_reject.HostProtocol}), game {_reject.HostGameVersion}");
		}
		foreach (var (rich2, flag2) in Chips())
		{
			stringBuilder.AppendLine((flag2 ? "[x] " : "[ ] ") + Plain(rich2));
		}
		if (HasProgress && _progressLeft != null)
		{
			stringBuilder.AppendLine();
			string text = ((_progressRight != null) ? Plain(_progressRight.text) : "");
			stringBuilder.AppendLine("Progress: " + Plain(_progressLeft.text) + ((text.Length > 0) ? ("  " + text) : ""));
		}
		if (IsReject)
		{
			stringBuilder.AppendLine();
			List<ModParity.Row> source = _reject?.ModRows ?? new List<ModParity.Row>();
			stringBuilder.AppendLine($"Installed mods ({Enumerable.Count(source, (ModParity.Row r) => r.IsProblem)} problems, {Enumerable.Count(source, (ModParity.Row r) => !r.IsProblem)} match)");
			AppendTable(stringBuilder, new string[4] { "Mod", "Yours", "Host", "Status" }, source.Select((ModParity.Row r) => new string[4]
			{
				r.Name ?? r.Guid,
				r.Yours.HasValue ? (r.Yours.Value.Version + " " + ModParity.Short(r.Yours.Value.Hash ?? "")) : "not installed",
				r.Host.HasValue ? (r.Host.Value.Version + " " + ModParity.Short(r.Host.Value.Hash ?? "")) : "not installed",
				ModStatusText(r) + ((r.Guid != null && r.Guid != r.Name) ? (" [" + r.Guid + "]") : "")
			}).ToList());
			List<ApiParity.MissingGroup> list = _reject?.MissingGroups ?? new List<ApiParity.MissingGroup>();
			if (list.Count > 0)
			{
				stringBuilder.AppendLine();
				stringBuilder.AppendLine("Missing COTL_API ids");
				foreach (ApiParity.MissingGroup item in list)
				{
					stringBuilder.AppendLine($"  {Plain(GroupName(item))}: {item.Count}");
					foreach (string key in item.Keys)
					{
						stringBuilder.AppendLine("    " + key);
					}
				}
			}
		}
		stringBuilder.AppendLine();
		if (_report == null)
		{
			stringBuilder.AppendLine("CultTweaker content: " + (_tweakerMissing ? "not checked, CultTweaker is not installed" : "not checked yet, the mod check comes first"));
		}
		else
		{
			stringBuilder.AppendLine("CultTweaker content (" + ContentCount() + ")");
			string text2 = (HasProgress ? "Received" : "Missing here");
			AppendTable(stringBuilder, new string[6] { "Folder", "Host items", "Files", text2, "Loads", "Status" }, _report.Rows.Select((ContentRow r) => ContentTableRow(r).Cells.Select(Plain).ToArray()).ToList());
			if (_report.InstallItems.Count > 0)
			{
				stringBuilder.AppendLine("Needs another mod: " + string.Join(", ", _report.InstallItems));
			}
			if (_report.AffectedItems.Count > 0)
			{
				stringBuilder.AppendLine("To download: " + string.Join(", ", _report.AffectedItems));
			}
		}
		return stringBuilder.ToString().TrimEnd();
	}

	private static void AppendTable(StringBuilder sb, string[] header, List<string[]> rows)
	{
		int[] widths = new int[header.Length];
		for (int i = 0; i < header.Length; i++)
		{
			widths[i] = header[i].Length;
			foreach (string[] row in rows)
			{
				if (i < row.Length && row[i] != null)
				{
					widths[i] = Math.Max(widths[i], row[i].Length);
				}
			}
		}
		Line(header);
		sb.AppendLine("  " + string.Join("-+-", widths.Select((int w) => new string('-', w))));
		foreach (string[] row2 in rows)
		{
			Line(row2);
		}
		void Line(IReadOnlyList<string> cells)
		{
			List<string> list = new List<string>();
			for (int j = 0; j < header.Length; j++)
			{
				string text = ((j < cells.Count) ? (cells[j] ?? "") : "");
				list.Add((j == header.Length - 1) ? text : text.PadRight(widths[j]));
			}
			sb.AppendLine("  " + string.Join(" | ", list).TrimEnd());
		}
	}

	private static string Plain(string rich)
	{
		if (string.IsNullOrEmpty(rich))
		{
			return "";
		}
		StringBuilder stringBuilder = new StringBuilder(rich.Length);
		bool flag = false;
		foreach (char c in rich)
		{
			if (c == '<')
			{
				flag = true;
			}
			else if (flag)
			{
				if (c == '>')
				{
					flag = false;
					stringBuilder.Append(' ');
				}
			}
			else
			{
				stringBuilder.Append(c);
			}
		}
		string text = stringBuilder.ToString();
		while (text.Contains("  "))
		{
			text = text.Replace("  ", " ");
		}
		return text.Replace(" )", ")").Replace("( ", "(").Trim();
	}

	private static string Plural(int count, string one, string many)
	{
		return count.ToString(CultureInfo.InvariantCulture) + " " + ((count == 1) ? one : many);
	}

	private static string JoinAnd(IReadOnlyList<string> items)
	{
		if (items.Count == 0)
		{
			return "";
		}
		if (items.Count == 1)
		{
			return items[0];
		}
		return Lang.Get("MP/Common/And", string.Join(", ", items.Take(items.Count - 1)), items[items.Count - 1]);
	}

	private static string MbNumber(long bytes)
	{
		return ((double)bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture);
	}

	private static string Mb(long bytes)
	{
		if (bytes > 0 && bytes < 104858)
		{
			return Math.Max(1L, bytes / 1024).ToString(CultureInfo.InvariantCulture) + " KB";
		}
		return MbNumber(bytes) + " MB";
	}

	private static string Rate(float bytesPerSecond)
	{
		if (bytesPerSecond >= 1048576f)
		{
			return (bytesPerSecond / 1048576f).ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";
		}
		return Mathf.Max(1f, bytesPerSecond / 1024f).ToString("0", CultureInfo.InvariantCulture) + " KB/s";
	}

	private static string Duration(float seconds)
	{
		int num = Mathf.Max(1, Mathf.RoundToInt(seconds));
		if (num < 90)
		{
			return Lang.Get("MP/Common/Seconds", num);
		}
		return Lang.Get("MP/Common/Minutes", Mathf.RoundToInt(seconds / 60f));
	}
}
