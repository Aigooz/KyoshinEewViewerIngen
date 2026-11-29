using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Android.App;
using Android.Content;
using AndroidX.Core.Content;
using CommunityToolkit.Mvvm.Messaging;
using KyoshinEewViewer.Android.ViewModels;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.Events;
using KyoshinEewViewer.CustomControl;
using KyoshinEewViewer.Map;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Services;
using KyoshinEewViewer.ViewModels;
using R3;
using SkiaSharp;
using System;
using System.ComponentModel;
using System.IO;
using System.Reactive.Linq;

namespace KyoshinEewViewer.Android.Controls;

public partial class MobileMainView : UserControl
{
	private readonly KyoshinEewViewerConfiguration _config;
	private IDisposable? _themeSubscription;
	private IDisposable? _replayNavigationSubscription;
	private MobileMainViewModel? _boundViewModel;
	private SeriesWindowViewModel? _boundReplayWindow;
	private bool _messagingRegistered;
	private bool _hasNavigatedToHome;
	private bool _hasNavigatedReplayMap;

	public MobileMainView()
	{
		InitializeComponent();
		_config = ServiceLocator.Current.RequireService<KyoshinEewViewerConfiguration>();

		AttachedToVisualTree += OnAttachedToVisualTree;
		DetachedFromVisualTree += OnDetachedFromVisualTree;
		DataContextChanged += OnDataContextChanged;
	}

	private void ResetMapPosition_Click(object? sender, RoutedEventArgs e)
	{
		if (!_config.Map.AutoFocus)
		{
			NavigateToHome(true);
			return;
		}

		if (_boundViewModel?.SelectedSeries?.Series.MapNavigationRequest is { } request)
			NavigateToRequest(request);
		else
			NavigateToHome(true);
	}

	private void ZoomIn_Click(object? sender, RoutedEventArgs e)
	{
		if (Map.Bounds.Width <= 0 || Map.Bounds.Height <= 0)
			return;
		Map.Zoom += 0.5;
	}

	private void ZoomOut_Click(object? sender, RoutedEventArgs e)
	{
		if (Map.Bounds.Width <= 0 || Map.Bounds.Height <= 0)
			return;
		Map.Zoom -= 0.5;
	}

	private void RegisterMapPosition_Click(object? sender, RoutedEventArgs e)
	{
		var halfPaddedRect = new PointD(Map.PaddedRect.Width / 2, -Map.PaddedRect.Height / 2);
		var centerPixel = Map.CenterLocation.ToPixel(Map.Zoom);
		_config.Map.Location1 = (centerPixel + halfPaddedRect).ToLocation(Map.Zoom);
		_config.Map.Location2 = (centerPixel - halfPaddedRect).ToLocation(Map.Zoom);
	}

	private void ShareMap_Click(object? sender, RoutedEventArgs e)
	{
		if (MainActivity.Current is not { } activity || activity.CacheDir?.AbsolutePath is not { } cachePath)
			return;

		string? filePath = null;
		try
		{
			var shareDirectory = Path.Combine(cachePath, "share");
			Directory.CreateDirectory(shareDirectory);
			filePath = Path.Combine(shareDirectory, $"kevi-map-{DateTime.Now:yyyyMMdd-HHmmss}.png");
			using (var stream = File.Create(filePath))
			{
				if (!Map.SaveToStream(stream, SKEncodedImageFormat.Png, 100))
				{
					ShowMapShareError(activity);
					return;
				}
			}

			var authority = $"{activity.PackageName}.fileprovider";
			var uri = FileProvider.GetUriForFile(activity, authority, new Java.IO.File(filePath));
			using var sendIntent = new Intent(Intent.ActionSend);
			sendIntent.SetType("image/png");
			sendIntent.PutExtra(Intent.ExtraStream, uri);
			sendIntent.AddFlags(ActivityFlags.GrantReadUriPermission);
			using var chooser = Intent.CreateChooser(
				sendIntent,
				KyoshinEewViewer.Localization.LocalizedExtension.Get("MobileShareMap"));
			activity.StartActivity(chooser);
		}
		catch (Exception ex)
		{
			global::Android.Util.Log.Error("KEViMapShare", $"Map share failed: {ex}");
			ShowMapShareError(activity);
		}
	}

	private static void ShowMapShareError(Activity activity)
		=> global::Android.Widget.Toast.MakeText(
			activity,
			KyoshinEewViewer.Localization.LocalizedExtension.Get("MobileMapShareFailed"),
			global::Android.Widget.ToastLength.Short)?.Show();

	private void OnAttachedToVisualTree(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
	{
		if (TopLevel.GetTopLevel(this) is { } topLevel && topLevel.InsetsManager is { } insets)
		{
			insets.DisplayEdgeToEdgePreference = true;
			insets.IsSystemBarVisible = true;
		}

		_themeSubscription ??= KyoshinEewViewerApp.Selector?.ObservePropertyChanged(x => x.SelectedWindowTheme)
			.Where(x => x != null)
			.Subscribe(x =>
			{
				Map.RefreshResourceCache(x!.Theme);
				MiniMap.RefreshResourceCache(x!.Theme);
				ReplayMap.RefreshResourceCache(x.Theme);
			});
		RegisterMessaging();
		Map.LayoutUpdated += OnMapLayoutUpdated;
		MiniMap.LayoutUpdated += OnMapLayoutUpdated;
		ReplayMap.LayoutUpdated += OnReplayMapLayoutUpdated;
		BindReplayWindow((DataContext as MobileMainViewModel)?.ReplayWindow);

		Dispatcher.UIThread.Post(() => FixedObjectRenderer.UpdateIntensityPaintCache(this));

		// PaddedRect は初回レイアウト後に確定するため、レイアウト後の UI キューへ二段で送る。
		Dispatcher.UIThread.Post(() => Dispatcher.UIThread.Post(() => NavigateToHome(false)));
	}

	private void OnDetachedFromVisualTree(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
	{
		_themeSubscription?.Dispose();
		_themeSubscription = null;
		Map.LayoutUpdated -= OnMapLayoutUpdated;
		MiniMap.LayoutUpdated -= OnMapLayoutUpdated;
		ReplayMap.LayoutUpdated -= OnReplayMapLayoutUpdated;
		_replayNavigationSubscription?.Dispose();
		_replayNavigationSubscription = null;
		_boundReplayWindow = null;
		if (_boundViewModel != null)
		{
			_boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;
			_boundViewModel = null;
		}
		_hasNavigatedToHome = false;
		_hasNavigatedReplayMap = false;
		if (_messagingRegistered)
		{
			StrongReferenceMessenger.Default.UnregisterAll(this);
			_messagingRegistered = false;
		}
	}

	private void OnMapLayoutUpdated(object? sender, EventArgs e)
	{
		if (_hasNavigatedToHome || Map.Bounds.Width <= 0 || Map.Bounds.Height <= 0)
			return;

		_hasNavigatedToHome = true;
		Map.LayoutUpdated -= OnMapLayoutUpdated;
		NavigateToHome(false);
		ResetMinimapPosition();
	}

	private void ResetMinimapPosition()
	{
		if (MiniMap.Bounds.Width <= 0 || MiniMap.Bounds.Height <= 0)
			return;
		MiniMap.Navigate(
			new RectD(new PointD(22.289, 121.207), new PointD(31.128, 132.100)),
			TimeSpan.Zero,
			true);
	}

	private void OnDataContextChanged(object? sender, EventArgs e)
	{
		if (_boundViewModel != null)
			_boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;
		_boundViewModel = DataContext as MobileMainViewModel;
		if (_boundViewModel != null)
			_boundViewModel.PropertyChanged += OnViewModelPropertyChanged;
		BindReplayWindow(_boundViewModel?.ReplayWindow);
	}

	private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(MobileMainViewModel.ReplayWindow))
			BindReplayWindow((sender as MobileMainViewModel)?.ReplayWindow);
	}

	private void BindReplayWindow(SeriesWindowViewModel? window)
	{
		if (ReferenceEquals(_boundReplayWindow, window))
		{
			if (window != null)
				Dispatcher.UIThread.Post(() => NavigateReplayMap(window.Series.MapNavigationRequest));
			return;
		}

		_replayNavigationSubscription?.Dispose();
		_replayNavigationSubscription = null;
		_boundReplayWindow = window;
		_hasNavigatedReplayMap = false;
		if (window == null)
			return;

		_replayNavigationSubscription = window.Series.ObservePropertyChanged(x => x.MapNavigationRequest)
			.Subscribe(request => Dispatcher.UIThread.Post(() => NavigateReplayMap(request)));
		Dispatcher.UIThread.Post(() => NavigateReplayMap(window.Series.MapNavigationRequest));
	}

	private void OnReplayMapLayoutUpdated(object? sender, EventArgs e)
	{
		if (_boundReplayWindow?.Series == null ||
			_hasNavigatedReplayMap ||
			ReplayMap.Bounds.Width <= 0 ||
			ReplayMap.Bounds.Height <= 0)
			return;

		_hasNavigatedReplayMap = true;
		NavigateReplayMap(_boundReplayWindow.Series.MapNavigationRequest);
	}

	private void NavigateReplayMap(MapNavigationRequest? request)
	{
		if (_boundReplayWindow?.Series == null)
			return;
		var duration = _config.Map.AutoFocusAnimation ? TimeSpan.FromSeconds(.3) : TimeSpan.Zero;
		if (request?.Bound is { } rect)
		{
			if (request.MustBound is { } mustBound)
				ReplayMap.Navigate(rect, duration, mustBound);
			else
				ReplayMap.Navigate(rect, duration);
		}
		else
		{
			ReplayMap.Navigate(
				new RectD(
					_config.Map.Location1.CastPoint(),
					_config.Map.Location2.CastPoint()),
				duration);
		}
		_hasNavigatedReplayMap = true;
	}

	private void RegisterMessaging()
	{
		if (_messagingRegistered)
			return;
		_messagingRegistered = true;

		StrongReferenceMessenger.Default.Register<MapNavigationRequest>(this, (_, request) =>
		{
			if (_config.Map.AutoFocus)
				NavigateToRequest(request);
		});
		StrongReferenceMessenger.Default.Register<RegistMapPositionRequested>(this, (_, _) =>
		{
			var halfPaddedRect = new PointD(Map.PaddedRect.Width / 2, -Map.PaddedRect.Height / 2);
			var centerPixel = Map.CenterLocation.ToPixel(Map.Zoom);
			_config.Map.Location1 = (centerPixel + halfPaddedRect).ToLocation(Map.Zoom);
			_config.Map.Location2 = (centerPixel - halfPaddedRect).ToLocation(Map.Zoom);
		});
		StrongReferenceMessenger.Default.Register<ShowSettingWindowRequested>(this, (_, _) =>
			Dispatcher.UIThread.Post(() => (DataContext as MobileMainViewModel)?.OpenSettings()));
		StrongReferenceMessenger.Default.Register<DebugWindowOpenRequested>(this, (_, _) =>
			Dispatcher.UIThread.Post(() => (DataContext as MobileMainViewModel)?.OpenSettings()));
	}

	private void NavigateToRequest(MapNavigationRequest? request)
	{
		if (request?.Bound is not { } rect)
		{
			NavigateToHome(true);
			return;
		}

		var duration = _config.Map.AutoFocusAnimation ? TimeSpan.FromSeconds(.3) : TimeSpan.Zero;
		if (request.MustBound is { } mustBound)
			Map.Navigate(rect, duration, mustBound);
		else
			Map.Navigate(rect, duration);
	}

	private void NavigateToHome(bool animate)
	{
		var duration = animate && _config.Map.AutoFocusAnimation ? TimeSpan.FromSeconds(.3) : TimeSpan.Zero;
		Map.Navigate(
			new RectD(
				_config.Map.Location1.CastPoint(),
				_config.Map.Location2.CastPoint()),
			duration);
	}

	private void CloseDashboard_Click(object? sender, RoutedEventArgs e)
		=> (DataContext as MobileMainViewModel)?.CloseDashboard();

	private void CloseSeriesDetail_Click(object? sender, RoutedEventArgs e)
		=> (DataContext as MobileMainViewModel)?.CloseSeriesDetail();

	private void SelectSeries_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Avalonia.Controls.Button { DataContext: MobileMainViewModel.MobileSeriesItem item })
			(DataContext as MobileMainViewModel)?.SelectSeries(item);
	}

	private void SettingsBack_Click(object? sender, RoutedEventArgs e)
	{
		if (DataContext is not MobileMainViewModel viewModel)
			return;
		if (viewModel.Settings.IsPageOpen)
			viewModel.Settings.BackToList();
		else
			viewModel.CloseSettings();
	}

	private void CloseSettings_Click(object? sender, RoutedEventArgs e)
		=> (DataContext as MobileMainViewModel)?.CloseSettings();

	private void OpenEew_Click(object? sender, RoutedEventArgs e)
		=> (DataContext as MobileMainViewModel)?.OpenCurrentEew();

	private void CloseReplay_Click(object? sender, RoutedEventArgs e)
		=> (DataContext as MobileMainViewModel)?.CloseReplay();

	private void ToggleReplayDetails_Click(object? sender, RoutedEventArgs e)
		=> (DataContext as MobileMainViewModel)?.ToggleReplayDetails();

	private void ReplayEventSelected(object? sender, SelectionChangedEventArgs e)
	{
		if (sender is not ComboBox combo ||
			combo.SelectedItem is not ReplayTimelineEvent marker ||
			DataContext is not MobileMainViewModel { Replay: { } replay })
			return;
		replay.ReplayFileInformationHost.SeekToEvent(marker);
		combo.SelectedIndex = -1;
	}

	private void SettingEntry_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Avalonia.Controls.Button { DataContext: MobileSettingEntry entry } &&
			DataContext is MobileMainViewModel { Settings: var settings })
			settings.SelectedEntry = entry;
	}

	private void OpenNotificationSettings_Click(object? sender, RoutedEventArgs e)
		=> MainActivity.OpenNotificationSettings();

	private void OpenBatterySettings_Click(object? sender, RoutedEventArgs e)
		=> MainActivity.OpenBatteryOptimizationSettings();

	private void OpenDndSettings_Click(object? sender, RoutedEventArgs e)
		=> MainActivity.OpenDndAccessSettings();

	private void OpenFeedback_Click(object? sender, RoutedEventArgs e)
		=> (DataContext as MobileMainViewModel)?.OpenFeedback();

	private void OpenVersion_Click(object? sender, RoutedEventArgs e)
		=> (DataContext as MobileMainViewModel)?.OpenVersion();
}
