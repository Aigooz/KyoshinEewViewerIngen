using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentAvalonia.UI.Controls;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Series.Qzss.Services;
using KyoshinEewViewer.Services;
using R3;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO.Ports;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Localization;

namespace KyoshinEewViewer.Series.Qzss.SettingPages;

public partial class QzssSettingPage : ObservableObject, ISettingPage
{
	public bool IsVisible => true;

	public string? Icon => "\xf7bf";

	public string Title => LocalizedExtension.Get("QzssTitle");
	public bool IsAndroid { get; } = OperatingSystem.IsAndroid();

	public Control DisplayControl => new QzssPage() { DataContext = this };

	public ISettingPage[] SubPages => [];

	public KyoshinEewViewerConfiguration Config { get; }
	public QzssConnector Connector { get; }

	public static Dictionary<QzssConnectionType, LocalizedValue> ConnectionTypeNames { get; } = new()
	{
		{ QzssConnectionType.Serial, LocalizedExtension.GetValue("QzssSerial") },
		{ QzssConnectionType.Tcp, LocalizedExtension.GetValue("QzssTcp") },
	};
	public Dictionary<QzssConnectionType, LocalizedValue> ConnectionTypeNamesForPlatform { get; } =
		OperatingSystem.IsAndroid()
			? new() { { QzssConnectionType.Tcp, LocalizedExtension.GetValue("QzssTcp") } }
			: ConnectionTypeNames;

	public bool IsSerialConnection => !IsAndroid && Config.Qzss.ConnectionType == QzssConnectionType.Serial;
	public bool IsTcpConnection => Config.Qzss.ConnectionType == QzssConnectionType.Tcp;

	[ObservableProperty]
	public partial string[] SerialPorts { get; set; } = OperatingSystem.IsAndroid() ? [] : SerialPort.GetPortNames();
	public int[] SerialBaudRates { get; } = [4800, 9600, 19200, 38400, 57600, 115200, 230400, 460800, 921600];

	// 更新レート(ms): 100ms=10Hz, 200ms=5Hz, 500ms=2Hz, 1000ms=1Hz
	public int[] SetupUpdateRates { get; } = [100, 200, 500, 1000];

	// ボーレート
	public int[] SetupBaudRates { get; } = [9600, 19200, 38400, 57600, 115200, 230400, 460800, 921600];

	private bool _isSettingUp;
	public bool IsSettingUp
	{
		get => _isSettingUp;
		set
		{
			SetProperty(ref _isSettingUp, value);
			OnPropertyChanged(nameof(CanRunSetup));
		}
	}

	// 設定の送信はシリアル接続でのみ行える
	public bool CanRunSetup => IsSerialConnection && Connector.IsConnected && !IsSettingUp;

	[ObservableProperty]
	public partial bool HasSetupSteps { get; set; }

	public ObservableCollection<SetupStep> SetupSteps { get; } = [];

	// 自動検出関連の状態
	private bool _isDetectingBaudRate;
	public bool IsDetectingBaudRate
	{
		get => _isDetectingBaudRate;
		private set
		{
			SetProperty(ref _isDetectingBaudRate, value);
			OnPropertyChanged(nameof(CanDetectBaudRate));
			OnPropertyChanged(nameof(CanEditConnection));
			OnPropertyChanged(nameof(DetectBaudRateButtonLabel));
		}
	}

	private int? _currentDetectingBaudRate;
	public int? CurrentDetectingBaudRate
	{
		get => _currentDetectingBaudRate;
		private set
		{
			SetProperty(ref _currentDetectingBaudRate, value);
			OnPropertyChanged(nameof(DetectBaudRateButtonLabel));
		}
	}

	public string DetectBaudRateButtonLabel => IsDetectingBaudRate
		? (CurrentDetectingBaudRate is { } rate ? string.Format(LocalizedExtension.Get("QzssCancelDetectBaudRateProgress"), rate) : LocalizedExtension.Get("QzssCancelDetectBaudRate"))
		: LocalizedExtension.Get("QzssDetectBaudRate");

	// 未接続かつポート選択済み、かつ検出中でない場合のみボタンを有効化
	// (検出中はキャンセル動作のため別途有効化する。CanDetectBaudRate は「新規に押下可能か」のみを表す)
	public bool CanDetectBaudRate =>
		!Config.Qzss.Connect
		&& !IsDetectingBaudRate
		&& !string.IsNullOrWhiteSpace(Config.Qzss.SerialPort);

	// 検出中は接続関連 UI を編集不可にする
	public bool CanEditConnection => !Config.Qzss.Connect && !IsDetectingBaudRate;

	private CancellationTokenSource? _detectCts;

	public QzssSettingPage(KyoshinEewViewerConfiguration config, QzssConnector connector)
	{
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
		Config = config;
		Connector = connector;
		Connector.ObservePropertyChanged(x => x.IsConnected).Subscribe(_ => OnPropertyChanged(nameof(CanRunSetup)));
		if (IsAndroid && Config.Qzss.ConnectionType == QzssConnectionType.Serial)
		{
			Config.Qzss.Connect = false;
			Config.Qzss.ConnectionType = QzssConnectionType.Tcp;
		}
		Config.Qzss.ObservePropertyChanged(x => x.ConnectionType).Subscribe(_ =>
		{
			OnPropertyChanged(nameof(IsSerialConnection));
			OnPropertyChanged(nameof(IsTcpConnection));
			OnPropertyChanged(nameof(CanRunSetup));
		});
		Config.Qzss.ObservePropertyChanged(x => x.Connect).Subscribe(_ =>
		{
			OnPropertyChanged(nameof(CanDetectBaudRate));
			OnPropertyChanged(nameof(CanEditConnection));
		});
		Config.Qzss.ObservePropertyChanged(x => x.SerialPort).Subscribe(_ =>
			OnPropertyChanged(nameof(CanDetectBaudRate)));
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
	{
		OnPropertyChanged(nameof(Title));
		OnPropertyChanged(nameof(DetectBaudRateButtonLabel));
		foreach (var step in SetupSteps)
			step.RefreshName();
	}

	public void UpdateSerialPorts()
	{
		if (!IsAndroid)
			SerialPorts = SerialPort.GetPortNames();
	}

	/// <summary>
	/// ボーレート自動検出を実行する。検出中に再度呼ばれた場合はキャンセル要求として扱う。
	/// </summary>
	public async Task DetectOrCancelBaudRate()
	{
		// 検出中ならキャンセル
		if (IsDetectingBaudRate)
		{
			_detectCts?.Cancel();
			return;
		}

		if (!CanDetectBaudRate)
			return;

		var settingWindow = ServiceLocator.Current.GetService<ISubWindowsService>()?.SettingWindow;

		var portName = Config.Qzss.SerialPort;
		if (string.IsNullOrWhiteSpace(portName))
			return;

		// 試行順: 現在設定中のボーレート → SerialBaudRates の残り
		var currentBaudRate = Config.Qzss.BaudRate;
		var orderedBaudRates = new[] { currentBaudRate }
			.Concat(SerialBaudRates.Where(r => r != currentBaudRate))
			.ToArray();

		using var cts = new CancellationTokenSource();
		_detectCts = cts;
		IsDetectingBaudRate = true;
		CurrentDetectingBaudRate = null;

		int? detected = null;
		var canceled = false;
		Exception? error = null;
		try
		{
			detected = await Connector.DetectBaudRateAsync(
				portName,
				orderedBaudRates,
				perRateTimeoutMs: 1500,
				onProgress: rate => Dispatcher.UIThread.Post(() => CurrentDetectingBaudRate = rate),
				cancellationToken: cts.Token);
		}
		catch (OperationCanceledException)
		{
			canceled = true;
		}
		catch (Exception ex)
		{
			error = ex;
		}
		finally
		{
			_detectCts = null;
			IsDetectingBaudRate = false;
			CurrentDetectingBaudRate = null;
		}

		if (canceled)
			return;

		if (error != null)
		{
			if (settingWindow != null)
				await new FAContentDialog
				{
					Title = LocalizedExtension.Get("QzssBaudDetectErrorTitle"),
					Content = string.Format(LocalizedExtension.Get("QzssBaudDetectError"), error.Message),
					CloseButtonText = "OK"
				}.ShowAsync(settingWindow);
			return;
		}

		if (detected is { } baudRate)
		{
			// 成功: ボーレートを設定し接続を開始する
			Config.Qzss.BaudRate = baudRate;
			Config.Qzss.Connect = true;
			return;
		}

		// 失敗: いずれのボーレートでも有効な受信を確認できなかった
		if (settingWindow != null)
			await new FAContentDialog
			{
				Title = LocalizedExtension.Get("QzssBaudDetectFailedTitle"),
				Content = LocalizedExtension.Get("QzssBaudDetectFailedMessage"),
				CloseButtonText = "OK"
			}.ShowAsync(settingWindow);
	}

	// CFG-SIGNAL-QZSS_ENA
	private const uint CfgSignalQzssEna = 0x10310024u;
	// CFG-SIGNAL-QZSS_L1S_ENA
	private const uint CfgSignalQzssL1sEna = 0x10310014u;
	// CFG-RATE-MEAS
	private const uint CfgRateMeas = 0x30210001u;
	// CFG-MSGOUT-UBX_RXM_SFRBX_UART1
	private const uint CfgMsgOutSfrbxUart1 = 0x20910232u;
	// CFG-MSGOUT-NMEA_ID_RMC_UART1
	private const uint CfgMsgOutRmcUart1 = 0x209100acu;
	// CFG-UART1-BAUDRATE
	private const uint CfgUart1BaudRate = 0x40520001u;

	public async Task SetupForUBlox()
	{
		var settingWindow = ServiceLocator.Current.GetService<ISubWindowsService>()?.SettingWindow;
		if (settingWindow == null)
			return;

		if (!Connector.IsConnected)
		{
			await new FAContentDialog
			{
				Title = LocalizedExtension.Get("QzssError"),
				Content = LocalizedExtension.Get("QzssNotConnected"),
				CloseButtonText = "OK"
			}.ShowAsync(settingWindow);
			return;
		}

		// 送信ステップを構築する
		var steps = new List<(SetupStep Step, Func<Task<bool>> Action)>();

		if (Config.Qzss.SetupSendSfrbx)
		{
			var step = new SetupStep("QzssSetupStepEnableSfrbx");
			steps.Add((step, () => Connector.SendCfgValSetAsync(CfgMsgOutSfrbxUart1, [0x01])));
		}
		if (Config.Qzss.SetupSendRmc)
		{
			var step = new SetupStep("QzssSetupStepEnableRmc");
			steps.Add((step, () => Connector.SendCfgValSetAsync(CfgMsgOutRmcUart1, [0x01])));
		}
		if (Config.Qzss.SetupEnableQzss)
		{
			var enableStep = new SetupStep("QzssSetupStepEnableQzss");
			steps.Add((enableStep, () => Connector.SendCfgValSetAsync(CfgSignalQzssEna, [0x01])));
			var l1sStep = new SetupStep("QzssSetupStepEnableL1s");
			steps.Add((l1sStep, () => Connector.SendCfgValSetAsync(CfgSignalQzssL1sEna, [0x01])));
		}
		if (Config.Qzss.SetupChangeUpdateRate)
		{
			var rate = (ushort)Config.Qzss.SetupUpdateRateMs;
			var step = new SetupStep("QzssSetupStepUpdateRate", rate);
			steps.Add((step, () => Connector.SendCfgValSetAsync(CfgRateMeas, [(byte)(rate & 0xFF), (byte)(rate >> 8)])));
		}

		// ボーレート変更は応答を受け取れなくなるため最後に実行(ACK 待機なし)
		SetupStep? baudRateStep = null;
		var changeBaudRate = Config.Qzss.SetupChangeBaudRate;
		if (changeBaudRate)
		{
			var baud = (uint)Config.Qzss.SetupBaudRate;
			baudRateStep = new SetupStep("QzssSetupStepBaudRate", baud);
		}

		if (steps.Count == 0 && baudRateStep == null)
		{
			await new FAContentDialog
			{
				Title = LocalizedExtension.Get("QzssNoSetupItemsTitle"),
				Content = LocalizedExtension.Get("QzssNoSetupItemsMessage"),
				CloseButtonText = "OK"
			}.ShowAsync(settingWindow);
			return;
		}

		SetupSteps.Clear();
		foreach (var (step, _) in steps)
			SetupSteps.Add(step);
		if (baudRateStep != null)
			SetupSteps.Add(baudRateStep);
		HasSetupSteps = true;

		IsSettingUp = true;
		var hasFailure = false;
		try
		{
			foreach (var (step, action) in steps)
			{
				step.Status = SetupStepStatus.Running;
				try
				{
					var ack = await action();
					step.Status = ack ? SetupStepStatus.Success : SetupStepStatus.Failed;
					if (!ack)
					{
						hasFailure = true;
						break;
					}
				}
				catch (Exception ex)
				{
					step.Message = ex.Message;
					step.Status = SetupStepStatus.Failed;
					hasFailure = true;
					break;
				}
				// 連続送信に対する余裕を持たせる
				await Task.Delay(50);
			}

			// 残りのステップを Skipped にマーク
			if (hasFailure)
			{
				foreach (var step in SetupSteps)
				{
					if (step.Status == SetupStepStatus.Pending)
						step.Status = SetupStepStatus.Skipped;
				}
			}
			else if (changeBaudRate && baudRateStep != null)
			{
				baudRateStep.Status = SetupStepStatus.Running;
				try
				{
					var baud = (uint)Config.Qzss.SetupBaudRate;
					await Connector.SendCfgValSetAsync(
						CfgUart1BaudRate,
						[(byte)(baud & 0xFF), (byte)((baud >> 8) & 0xFF), (byte)((baud >> 16) & 0xFF), (byte)((baud >> 24) & 0xFF)],
						waitAck: false);
					baudRateStep.Status = SetupStepStatus.Success;
					await Connector.ReconnectWithBaudRateAsync(Config.Qzss.SetupBaudRate);
				}
				catch (Exception ex)
				{
					baudRateStep.Message = ex.Message;
					baudRateStep.Status = SetupStepStatus.Failed;
					hasFailure = true;
				}
			}

			if (hasFailure)
			{
				await new FAContentDialog
				{
					Title = LocalizedExtension.Get("QzssSetupFailedTitle"),
					Content = LocalizedExtension.Get("QzssSetupFailedMessage"),
					CloseButtonText = "OK"
				}.ShowAsync(settingWindow);
			}
			else
			{
				var msg = changeBaudRate
					? string.Format(LocalizedExtension.Get("QzssSetupReconnect"), Config.Qzss.SetupBaudRate)
					: LocalizedExtension.Get("QzssSetupComplete");
				await new FAContentDialog
				{
					Title = LocalizedExtension.Get("QzssSetupCompleteTitle"),
					Content = msg,
					CloseButtonText = "OK"
				}.ShowAsync(settingWindow);
			}
		}
		finally
		{
			IsSettingUp = false;
		}
	}
}

public enum SetupStepStatus
{
	Pending,
	Running,
	Success,
	Failed,
	Skipped,
}

public partial class SetupStep : ObservableObject
{
	private readonly string _resourceKey;
	private readonly object?[] _arguments;
	public string Name => _arguments.Length == 0
		? LocalizedExtension.Get(_resourceKey)
		: string.Format(LocalizedExtension.Get(_resourceKey), _arguments);

	private SetupStepStatus _status = SetupStepStatus.Pending;
	public SetupStepStatus Status
	{
		get => _status;
		set
		{
			SetProperty(ref _status, value);
			OnPropertyChanged(nameof(IsPending));
			OnPropertyChanged(nameof(IsRunning));
			OnPropertyChanged(nameof(IsSuccess));
			OnPropertyChanged(nameof(IsFailed));
			OnPropertyChanged(nameof(IsSkipped));
		}
	}

	public bool IsPending => Status == SetupStepStatus.Pending;
	public bool IsRunning => Status == SetupStepStatus.Running;
	public bool IsSuccess => Status == SetupStepStatus.Success;
	public bool IsFailed => Status == SetupStepStatus.Failed;
	public bool IsSkipped => Status == SetupStepStatus.Skipped;

	[ObservableProperty]
	public partial string? Message { get; set; }

	public SetupStep(string resourceKey, params object?[] arguments)
	{
		_resourceKey = resourceKey;
		_arguments = arguments;
	}

	public void RefreshName() => OnPropertyChanged(nameof(Name));
}
