using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FluentAvalonia.UI.Controls;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.Events;
using KyoshinEewViewer.CustomControl;
using KyoshinEewViewer.Events;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinEewViewer.JmaXmlParser;
using KyoshinEewViewer.Map;
using KyoshinEewViewer.Map.Data;
using KyoshinEewViewer.Series.Earthquake.Events;
using KyoshinEewViewer.Series.Earthquake.Models;
using KyoshinEewViewer.Series.Earthquake.Services;
using KyoshinEewViewer.Series.Earthquake.SettingPages;
using KyoshinEewViewer.Series.Earthquake.Templates;
using KyoshinEewViewer.Series.Earthquake.Workflow;
using KyoshinEewViewer.Services;
using KyoshinEewViewer.Services.TelegramPublishers;
using KyoshinEewViewer.Services.Workflows.BuiltinActions;
using KyoshinEewViewer.Localization;
using R3;
using WorkflowsNamespace = KyoshinEewViewer.Services.Workflows;
using KyoshinMonitorLib;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reactive.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Location = KyoshinMonitorLib.Location;
using Observable = System.Reactive.Linq.Observable;
using Microsoft.Extensions.Logging;

namespace KyoshinEewViewer.Series.Earthquake;

public partial class EarthquakeSeries : SeriesBase
{
	public static SeriesMeta MetaData { get; } = new(typeof(EarthquakeSeries), "earthquake", "地震情報", new FAFontIconSource { Glyph = "\xf05a", FontFamily = new(Utils.IconFontName) }, true, "震源･震度情報を受信･表示します。");

	public bool IsDebugBuild { get; }
#if DEBUG
			= true;
#endif

	private SoundCategory SoundCategory { get; } = new("Earthquake", "地震情報");
	private Sound UpdatedSound { get; }
	private Sound IntensityUpdatedSound { get; }
	private Sound UpdatedTrainingSound { get; }
	private Sound ForeignUpdatedSound { get; }

	private ILogger Logger { get; }
	private KyoshinMonitorSeries? KyoshinMonitorSeries => ServiceLocator.Current.GetService(typeof(KyoshinMonitorSeries)) as KyoshinMonitorSeries;
	public KyoshinEewViewerConfiguration Config { get; }
	private NotificationService NotificationService { get; }
	private TelegramProvideService TelegramProvideService { get; }
	private WorkflowService WorkflowService { get; }
	public EarthquakeWatchService Service { get; set; }

	private EarthquakeLayer EarthquakeLayer { get; } = new();
	private MapData? MapData { get; set; }
	private static readonly Uri EqdbApiUri = new("https://www.data.jma.go.jp/eqdb/data/shindo/api/");
	private static readonly HttpClient HistoricalHttpClient = new(new SocketsHttpHandler
	{
		AutomaticDecompression = DecompressionMethods.All,
		MaxConnectionsPerServer = 8,
		PooledConnectionLifetime = TimeSpan.FromMinutes(15),
	});
	private readonly JmaStationWaveformService _localWaveformImporter = new(HistoricalHttpClient);
	private static readonly object HistoricalDetailCacheLock = new();
	private static readonly Dictionary<string, (DateTime FetchedAt, JmaEqdbData Data)> HistoricalDetailCache = new(StringComparer.Ordinal);
	private readonly record struct HistoricalRangeCacheKey(DateTime Start, DateTime End, string? MinimumIntensityCode);
	private static readonly object HistoricalRangeCacheLock = new();
	private static readonly Dictionary<HistoricalRangeCacheKey, (DateTime FetchedAt, JsonElement[] Results)> HistoricalRangeCache = [];
	private CancellationTokenSource? _historicalSearchCancellation;
	private static readonly IReadOnlyDictionary<string, (int PrefectureCode, int MunicipalityCode, string MunicipalityName, string StationName, int SubdivisionCode, string SubdivisionName)> HistoricalStationInfoByName =
		CsvDictionary.AreaForecastLocalE_AreaInformationCity_PointSeismicIntensity.Values
			.Select(info => (info.PrefectureCode, info.MunicipalityCode, info.MunicipalityName, info.StationName, info.SubdivisionCode, info.SubdivisionName))
			.GroupBy(info => NormalizeStationName(info.StationName), StringComparer.Ordinal)
			.ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

	public EarthquakeSeries(
		ILogger<EarthquakeSeries> logger,
		KyoshinEewViewerConfiguration config,
		EarthquakeWatchService watchService,
		WorkflowService workflowService,
		SoundPlayerService soundPlayer,
		TelegramProvideService telegramProvider,
		NotificationService notifyService) : base(MetaData)
	{
		Logger = logger;
		Config = config;
		TelegramProvideService = telegramProvider;
		NotificationService = notifyService;
		WorkflowService = workflowService;

		UpdatedSound = soundPlayer.RegisterSound(SoundCategory, "Updated", "地震情報の更新", "{int}: 最大震度 [？,0,1,...,6-,6+,7]", new() { { "int", "4" }, { "sound", JQuakeSoundPreset.EarthquakeFile("4") } });
		IntensityUpdatedSound = soundPlayer.RegisterSound(SoundCategory, "IntensityUpdated", "震度の更新", "{int}: 最大震度 [？,0,1,...,6-,6+,7]", new() { { "int", "4" }, { "sound", JQuakeSoundPreset.EarthquakeFile("4") } });
		UpdatedTrainingSound = soundPlayer.RegisterSound(SoundCategory, "TrainingUpdated", "地震情報の更新(訓練)", "{int}: 最大震度 [？,0,1,...,6-,6+,7]", new() { { "int", "6+" }, });
		ForeignUpdatedSound = soundPlayer.RegisterSound(SoundCategory, "ForeignUpdated", "遠地地震情報の更新");

		//ProcessHistoryXml = ReactiveCommand.CreateFromTask<string>(async id =>
		//{
		//	try
		//	{
		//		if (await CacheService.GetTelegramAsync(id) is { } stream)
		//		{
		//			ProcessXml(stream, SelectedEarthquake);
		//			TelegramProcessError = null;
		//		}
		//	}
		//	catch (Exception ex)
		//	{
		//		TelegramProcessError = ex.Message;
		//		EarthquakeLayer.ClearPoints();
		//		CustomColorMap = null;
		//		ObservationIntensityGroups = null;
		//	}
		//});

		Service = watchService;
		HistoricalEarthquakeItems.CollectionChanged += (_, _) => OnPropertyChanged(nameof(DisplayedEarthquakes));

		MapDisplayParameter = new() {
			Padding = new(240, 0, 0, 0),
			OverlayLayers = [EarthquakeLayer],
		};
		IsHistoryShown = Config.Earthquake.ShowHistory;

		Service.SourceSwitching
			.ObserveOn(UiScheduler.Instance)
			.Subscribe(_ =>
			{
				IsFault = false;
				IsLoading = true;
			});

		Service.SourceSwitched
			.ObserveOn(UiScheduler.Instance)
			.Select(s => Observable.FromAsync(async () =>
			{
				SourceString = s;
				if (Config.Notification.SwitchEqSource)
					NotificationService?.Notify(
						"地震情報",
						s + "で地震情報を受信しています。",
						Notification.NotificationUrgency.Low,
						Meta.Key);
				IsLoading = false;
				if (Service.Earthquakes.Count <= 0)
				{
					CurrentEvent = null;
					return;
				}
				await ProcessEarthquakeEvent(Service.Earthquakes[0]);
			}))
			.Concat()
			.Subscribe(_ => { }, ex => Logger.LogError(ex, "受信元切替後の処理中に例外が発生しました"));

		Service.EarthquakeUpdated
			.Where(u => !u.IsBulkInserting)
			.ObserveOn(UiScheduler.Instance)
			.Select(u => Observable.FromAsync(async () =>
			{
				var eq = u.Earthquake;
				var fragment = u.Fragment;
				var prevInt = u.PreviousMaxIntensity;

				await ProcessEarthquakeEvent(eq);
				StrongReferenceMessenger.Default.Send(new EarthquakeInformationUpdated(eq));

				if (fragment == null)
					return;
				workflowService.PublishEvent(new EarthquakeInformationEvent(this)
				{
					UpdatedAt = eq.UpdatedTime,
					LatestInformationName = fragment.Title,

					EarthquakeId = eq.EventId,
					IsTrainingOrTest = eq.IsTraining || eq.IsTest,
					IsVolcano = eq.IsVolcano,
					VolcanoName = eq.VolcanoName,
					DetectedAt = eq.IsDetectionTime ? eq.Time : null,

					MaxIntensity = eq.Intensity,
					PreviousMaxIntensity = prevInt,
					MaxLpgmIntensity = eq.LpgmIntensity,
					Hypocenter = eq.IsHypocenterAvailable ? new(
						eq.Time,
						eq.Place,
						eq.Location,
						eq.Magnitude,
						eq.MagnitudeAlternativeText,
						eq.Depth,
						eq.IsNoDepthData,
						eq.IsVeryShallow,
						eq.IsForeign
					) : null,

					Comment = eq.Comment,
					FreeFormComment = eq.FreeFormComment,

					IsCancelled = eq.IsCancelled,
					IsHypocenterOnly = eq.IsHypocenterOnly,
					IsDetailIntensityApplied = eq.IsDetailIntensityApplied,
				});

				var intStr = eq.Intensity.ToShortString().Replace('*', '-');
				var soundParameters = new Dictionary<string, string> { { "int", intStr }, { "sound", JQuakeSoundPreset.EarthquakeFile(intStr) } };
				if (
					(!eq.IsTraining || !UpdatedTrainingSound.Play(new() { { "int", intStr } })) &&
					(!eq.IsForeign || !ForeignUpdatedSound.Play()) &&
					(eq.Intensity == prevInt || !IntensityUpdatedSound.Play(soundParameters))
				)
					UpdatedSound.Play(soundParameters);
			}))
			.Concat()
			.Subscribe(_ => { }, ex => Logger.LogError(ex, "地震情報更新処理中に例外が発生しました"));

		Service.Failed
			.ObserveOn(UiScheduler.Instance)
			.Subscribe(_ =>
			{
				IsFault = true;
				IsLoading = false;
			});

		RegisterSystemWorkflows();
	}

	public async Task Restart()
	{
		IsFault = false;
		IsLoading = true;
		await TelegramProvideService.RestoreAsync();
	}

	public override Size MinViewSize { get; } = new(800, 600);

	private EarthquakeView? _control;
	public override Control DisplayControl => _control ?? throw new InvalidOperationException("初期化前にコントロールが呼ばれています");
	public override ISettingPage[] SettingPages => [
		new BasicSettingPage<EarthquakePage>("\xf05a", Localization.LocalizedExtension.GetValue("SettingPage_Earthquake"), []),
	];

	public override void Initialize()
	{
		StrongReferenceMessenger.Default.Register<ProcessJmaEqdbRequested>(this, async (_, x) => await ProcessJmaEqdbAsync(x.Id));
		StrongReferenceMessenger.Default.Register<MapLoaded>(this, (_, x) => MapData = x.Data);
	}

	public override void RecreateDisplayControl()
	{
		_control = new EarthquakeView { DataContext = this };
		// if (Service.Earthquakes.Count > 0 && !IsLoading)
		// 	ProcessEarthquakeEvent(Service.Earthquakes[0]).ConfigureAwait(false);
	}

	public async Task OpenXml()
	{
		try
		{
			if (_control == null || Service == null || KyoshinEewViewerApp.TopLevelControl is not { } tlc)
				return;
			var files = await tlc.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions()
			{
				Title = LocalizedExtension.Get("OpenXmlFilePickerTitle"),
				FileTypeFilter = [
					FilePickerFileTypes.All,
				],
				AllowMultiple = false,
			});
			if (files is not { Count: > 0 } || !files[0].Name.EndsWith(".xml"))
				return;
			if (await Service.ProcessInformation(new FakeTelegram(files[0]), true) is { } eq)
				await ProcessEarthquakeEvent(eq);
			TelegramProcessError = null;
		}
		catch (Exception ex)
		{
			Logger?.LogWarning(ex, "外部XMLの読み込みに失敗しました");

			TelegramProcessError = ex.Message;
			ResetView();
		}
	}
	private partial class FakeTelegram(IStorageFile file) : Telegram("", "", file.Name, DateTime.Now)
	{
		public override void Cleanup() { }
		public override Task<Stream> GetBodyAsync() => file.OpenReadAsync();
	}

	/// <summary>
	/// 地震情報一覧からの選択処理
	/// </summary>
	/// <param name="eq">選ばれた項目</param>
	/// <returns></returns>
	private async Task ProcessEarthquakeEvent(EarthquakeEvent eq)
	{
		if (_control == null || Service == null)
			return;
		foreach (var e in Service.Earthquakes.ToArray())
			if (e != null)
				e.IsSelecting = e == eq;
		CurrentEvent = eq;

		try
		{
			ResetView();

			// TODO 電文を選べるようにする
			var lastFragment = eq.Fragments.LastOrDefault(f => f is IntensityInformationFragment or HypocenterAndIntensityInformationFragment and not LpgmIntensityInformationFragment)
				?? eq.Fragments.LastOrDefault();
			if (lastFragment != null)
			{
				await ProcessInformationFragment(eq, lastFragment);
				TelegramProcessError = null;
			}
		}
		catch (Exception ex)
		{
			TelegramProcessError = ex.Message;
			ResetView();
			Logger.LogError(ex, "表示のための電文の読み込みに失敗しました");
		}
	}

	private void ResetView()
	{
		EarthquakeLayer.ClearPoints();
		MapDisplayParameter = MapDisplayParameter with { CustomColorMap = null };
		MapNavigationRequest = null;
		ObservationIntensityGroups = null;
		RemarksIntensities = null;
	}

	/// <summary>
	/// 震度の並び替えに使用する値を取得する 震度不明は5弱の直前に配置する
	/// </summary>
	private static int GetIntensityOrder(JmaIntensity intensity)
		=> intensity switch { JmaIntensity.Unknown => ((int)JmaIntensity.Int5Lower * 10) - 1, _ => (int)intensity * 10 };

	//public ReactiveCommand<string, Unit> ProcessHistoryXml { get; }

	// 仮 内部でbodyはdisposeします
	private async Task ProcessInformationFragment(EarthquakeEvent evt, EarthquakeInformationFragment targetFragment)
	{
		var zoomPoints = new List<Location>();
		var hypocenters = new List<(Location Location, Location? Error)>();
		var areaItems = new Dictionary<JmaIntensity, List<(Location Location, string Name)>>();
		var cityItems = new Dictionary<JmaIntensity, List<(Location Location, string Name)>>();
		var stationItems = new Dictionary<JmaIntensity, List<(Location Location, string Name)>>();

		// 震源に関する情報を解析する XMLからは処理しない
		Location? ProcessHypocenter()
		{
			if (evt?.Location == null)
				return null;

			hypocenters.Add((evt.Location, evt.LocationError));
			return evt.Location;
		}

		// 観測情報が存在する情報の場合読み込む
		if (targetFragment is IntensityInformationFragment or HypocenterAndIntensityInformationFragment)
		{
			var colorMap = new Dictionary<LandLayerType, Dictionary<long, SKColor>>();
			var pointGroups = new List<ObservationIntensityGroup>();

			await using var stream = await targetFragment.BasedTelegram.GetBodyAsync();
			using var report = new JmaXmlDocument(stream);

			// 観測点に関する情報を解析する
			void ProcessDetailPoints(bool onlyAreas)
			{
				if (report.EarthquakeBody.Intensity?.Observation is not { } observation)
					return;

				// 細分区域
				var mapSub = new Dictionary<long, SKColor>();
				var mapMun = new Dictionary<long, SKColor>();

				FeatureLayer? cityLayer = null;
				MapData?.TryGetLayer(LandLayerType.MunicipalityEarthquakeTsunamiArea, out cityLayer);
				FeatureLayer? areaLayer = null;
				MapData?.TryGetLayer(LandLayerType.EarthquakeInformationSubdivisionArea, out areaLayer);

				// 都道府県
				foreach (var pref in observation.Prefs)
				{
					foreach (var area in pref.Areas)
					{
						var areaIntensity = area.MaxInt?.ToJmaIntensity() ?? JmaIntensity.Unknown;

						foreach (var city in area.Cities)
						{
							var cityIntensity = city.MaxInt?.ToJmaIntensity() ?? JmaIntensity.Unknown;

							foreach (var station in city.IntensityStations)
							{
								var stationIntensity = station.Int?.ToJmaIntensity() ?? JmaIntensity.Unknown;

								pointGroups.AddStation(stationIntensity, pref.Name, pref.Code, city.Name, city.Code, station.Name, station.Code);

								// 観測点座標の定義が存在する場合
								if (Service?.Stations != null)
								{
									var stInfo = Service.Stations.Items?.FirstOrDefault(s => s.Code == station.Code);
									if (stInfo?.GetLocation() is not { } stationLoc)
										continue;
									if (!stationItems.TryGetValue(stationIntensity, out var stations))
										stationItems[stationIntensity] = stations = [];
									stations.Add((stationLoc, station.Name));

									zoomPoints.Add(new Location(stationLoc.Latitude - .1f, stationLoc.Longitude - .1f));
									zoomPoints.Add(new Location(stationLoc.Latitude + .1f, stationLoc.Longitude + .1f));
								}
							}

							// 色塗り用のデータをセット
							if (Config.Earthquake.FillDetail)
								mapMun[city.Code] = FixedObjectRenderer.IntensityPaintCache[cityIntensity].Background.Color;

							// 観測点座標の定義が存在しない場合
							var cityLoc = RegionCenterLocations.Default.GetLocation(LandLayerType.MunicipalityEarthquakeTsunamiArea, city.Code);
							if (cityLoc == null)
								continue;
							if (!cityItems.TryGetValue(cityIntensity, out var cities))
								cityItems[cityIntensity] = cities = [];
							cities.Add((cityLoc, city.Name));

							if (cityLayer == null)
							{
								zoomPoints.Add(new Location(cityLoc.Latitude - .1f, cityLoc.Longitude - .1f));
								zoomPoints.Add(new Location(cityLoc.Latitude + .1f, cityLoc.Longitude + .1f));
							}
							else
							{
								foreach (var cityPoly in cityLayer.FindPolygon(city.Code))
								{
									zoomPoints.Add(cityPoly.BoundingBox.TopLeft.CastLocation());
									zoomPoints.Add(cityPoly.BoundingBox.BottomRight.CastLocation());
								}
							}
						}

						var areaLoc = RegionCenterLocations.Default.GetLocation(LandLayerType.EarthquakeInformationSubdivisionArea, area.Code);
						if (areaLoc != null)
						{
							if (!areaItems.TryGetValue(areaIntensity, out var areas))
								areaItems[areaIntensity] = areas = [];
							areas.Add((areaLoc, area.Name));
						}

						// 震度速報と詳細観測報では、細分区域ごとの最高震度を塗り分ける。
						if ((onlyAreas && Config.Earthquake.FillSokuhou) || (!onlyAreas && Config.Earthquake.FillDetail))
							mapSub[area.Code] = FixedObjectRenderer.IntensityPaintCache[areaIntensity].Background.Color;

						// 震度速報など、細分区域単位でパースする場合
						if (onlyAreas)
						{
							pointGroups.AddArea(areaIntensity, pref.Name, pref.Code, area.Name, area.Code);

							if (areaLayer == null && areaLoc != null)
							{
								zoomPoints.Add(new Location(areaLoc.Latitude - .1f, areaLoc.Longitude - 1f));
								zoomPoints.Add(new Location(areaLoc.Latitude + .1f, areaLoc.Longitude + 1f));
							}
							if (areaLayer != null)
							{
								foreach (var p in areaLayer.FindPolygon(area.Code))
								{
									zoomPoints.Add(p.BoundingBox.TopLeft.CastLocation());
									zoomPoints.Add(p.BoundingBox.BottomRight.CastLocation());
								}
							}
						}
					}
				}

				colorMap[LandLayerType.EarthquakeInformationSubdivisionArea] = mapSub;
				colorMap[LandLayerType.MunicipalityEarthquakeTsunamiArea] = mapMun;
			}

			switch (report.Control.Title)
			{
				case "震源・震度に関する情報":
					ProcessDetailPoints(false);
					break;
				case "震度速報":
					ProcessDetailPoints(true);
					break;
			}

			MapDisplayParameter = MapDisplayParameter with { CustomColorMap = colorMap };
			ObservationIntensityGroups = pointGroups.OrderByDescending(g => GetIntensityOrder(g.Intensity)).ToArray();
		}

		// 震央座標を取得して描画優先度が震央に近い順になるようにソート
		var hypocenter = ProcessHypocenter();
		if (hypocenter != null)
		{
			SortItems(hypocenter, areaItems);
			SortItems(hypocenter, cityItems);
			SortItems(hypocenter, stationItems);

			// 地震の規模に応じて表示範囲を変更する
			var size = .1f;
			if (evt.Magnitude >= 4)
				size = .3f;
			if ((evt.Magnitude >= 6 && evt.IsForeign) || evt.IsVolcano)
				size = 30;

			zoomPoints.Add(new Location(hypocenter.Latitude - size, hypocenter.Longitude - size));
			zoomPoints.Add(new Location(hypocenter.Latitude + size, hypocenter.Longitude + size));
		}
		// 震度1以上の場合、地図上に描画される観測震度を凡例として表示させる
		if (evt.Intensity >= JmaIntensity.Int1)
		{
			var intensities = areaItems.Keys.Concat(cityItems.Keys).Concat(stationItems.Keys)
				.Distinct()
				.OrderByDescending(GetIntensityOrder)
				.ToArray();
			RemarksIntensities = intensities.Length > 0 ? intensities : null;
		}

		EarthquakeLayer.UpdatePoints(hypocenters, areaItems, cityItems.Count != 0 ? cityItems : null, stationItems.Count != 0 ? stationItems : null);

		// 自動ズーム範囲を計算
		if (zoomPoints.Count <= 0)
			return;

		MapNavigationRequest = new(zoomPoints.CalcRect());
	}

	public async Task ProcessJmaEqdbAsync(string eventId)
	{
		var subdivisionObservations = new List<(int SubdivisionCode, JmaIntensity Intensity)>();
		try
		{
			JmaEqdbData? data;
			lock (HistoricalDetailCacheLock)
				data = HistoricalDetailCache.TryGetValue(eventId, out var cached) && DateTime.UtcNow - cached.FetchedAt < TimeSpan.FromHours(6)
					? cached.Data
					: null;
			data ??= await HistoricalReplayDataStore.Default.ReadAsync<JmaEqdbData>(HistoricalReplayDataStore.EarthquakePath(eventId), CancellationToken.None);
			if (data == null)
			{
				using var content = new MultipartFormDataContent
				{
					{ new StringContent("event"), "mode" },
					{ new StringContent(eventId), "id" },
				};
				using var response = await HistoricalHttpClient.PostAsync(EqdbApiUri, content);
				if (!response.IsSuccessStatusCode)
					throw new EarthquakeTelegramParseException("震度データベースからの取得に失敗しました: " + response.StatusCode);

				await using var stream = await response.Content.ReadAsStreamAsync();
				data = await JsonSerializer.DeserializeAsync<JmaEqdbData>(stream);
				if (data?.Res != null)
				{
					await HistoricalReplayDataStore.Default.WriteAsync(HistoricalReplayDataStore.EarthquakePath(eventId), data, CancellationToken.None);
					lock (HistoricalDetailCacheLock)
					{
						if (HistoricalDetailCache.Count >= 64)
							HistoricalDetailCache.Remove(HistoricalDetailCache.Keys.First());
						HistoricalDetailCache[eventId] = (DateTime.UtcNow, data);
					}
				}
			}
			if (data?.Res == null)
				throw new EarthquakeTelegramParseException("震度データベースのレスポンスのパースに失敗しました");

			var stationItems = new Dictionary<JmaIntensity, List<(Location Location, string Name)>>();
			var zoomPoints = new List<Location>();
			var pointGroups = new List<ObservationIntensityGroup>();
			var hypocenters = new List<(Location Location, Location? Error)>();

			EarthquakeEvent? eq = CurrentEvent?.EventId == eventId ? CurrentEvent : null;

			if (data.Res.HypoCenters == null)
				throw new EarthquakeTelegramParseException("震源情報が見つかりません");

			// 震源情報をセット
			foreach (var hypo in Enumerable.Reverse(data.Res.HypoCenters))
			{
				eq ??= new EarthquakeEvent(hypo.Id ?? eventId);

				if (hypo.Location == null)
					continue;

				eq.Place = hypo.Name;
				if (!DateTime.TryParse(hypo.OccurrenceTime, out var ot))
					throw new EarthquakeTelegramParseException("日付がパースできません");
				eq.Time = ot;
				eq.Location = hypo.Location;
				eq.Intensity = hypo.MaxIntensity;
				eq.Depth = hypo.DepthKm ?? -1;
				eq.UpdatedTime = ot;
				eq.Comment = "出典: 気象庁 震度データベース";
				if (float.TryParse(hypo.Magnitude, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var magnitude))
					eq.Magnitude = magnitude;
				else
					eq.MagnitudeAlternativeText = hypo.Magnitude;

				hypocenters.Add((hypo.Location, null));
			}
			if (eq == null)
				throw new EarthquakeTelegramParseException("地震情報を組み立てることができませんでした");
			eq.IsHypocenterOnly = false;
			eq.IsDetailIntensityApplied = true;

			// 観測点情報をセット
			if (data.Res.IntensityStations == null)
				throw new EarthquakeTelegramParseException("震源情報が見つかりません");

			foreach (var st in data.Res.IntensityStations)
			{
				if (st.Location == null)
					continue;

				if (!stationItems.TryGetValue(st.Intensity, out var stations))
					stationItems[st.Intensity] = stations = [];
				stations.Add((st.Location, st.Name ?? "不明"));

				zoomPoints.Add(new Location(st.Location.Latitude - .1f, st.Location.Longitude - .1f));
				zoomPoints.Add(new Location(st.Location.Latitude + .1f, st.Location.Longitude + .1f));

				var stationCode = int.TryParse(st.Code, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedStationCode) ? parsedStationCode : 0;
				if (TryGetHistoricalStationInfo(st.Code, st.Name, out var stationInfo) &&
					CsvDictionary.AreaInformationPrefectureEarthquake.TryGetValue(stationInfo.PrefectureCode, out var prefectureName))
				{
					subdivisionObservations.Add((stationInfo.SubdivisionCode, st.Intensity));

					pointGroups.AddStation(
						st.Intensity,
						prefectureName,
						stationInfo.PrefectureCode,
						stationInfo.MunicipalityName,
						stationInfo.MunicipalityCode,
						st.Name ?? stationInfo.StationName,
						st.Code ?? stationInfo.StationName);
				}
				else
				{
					pointGroups.AddArea(st.Intensity, "不明", 0, st.Name ?? "不明", stationCode);
				}
			}

			var hcLoc = hypocenters.Count > 0 ? hypocenters[^1].Location : null;
			if (hcLoc != null)
				SortItems(hcLoc, stationItems);


			if (zoomPoints.Count != 0)
			{
				MapNavigationRequest = new(zoomPoints.CalcRect());
			}

			if (CurrentEvent != eq)
			{
				eq.IsSelecting = true;
				CurrentEvent = eq;
			}
			EarthquakeLayer.UpdatePoints(hypocenters, null, null, stationItems);
			ObservationIntensityGroups = pointGroups.OrderByDescending(g => GetIntensityOrder(g.Intensity)).ToArray();

			// 震度1以上の場合、地図上に描画される観測震度を凡例として表示させる
			if (eq.Intensity >= JmaIntensity.Int1 && stationItems.Count > 0)
				RemarksIntensities = stationItems.Keys.OrderByDescending(GetIntensityOrder).ToArray();

			TelegramProcessError = null;
		}
		catch (Exception ex)
		{
			TelegramProcessError = ex.Message;
			EarthquakeLayer.ClearPoints();
			ObservationIntensityGroups = null;
			RemarksIntensities = null;
			Logger.LogWarning(ex, "気象庁震度データベースの地震詳細を取得できませんでした: {EventId}", eventId);
		}

		var subdivisionColors = GetMaximumSubdivisionIntensities(subdivisionObservations).ToDictionary(
			p => (long)p.Key,
			p => FixedObjectRenderer.IntensityPaintCache[p.Value].Background.Color);
		MapDisplayParameter = MapDisplayParameter with
		{
			CustomColorMap = subdivisionColors.Count == 0 ? null : new()
			{
				[LandLayerType.EarthquakeInformationSubdivisionArea] = subdivisionColors,
			},
		};
	}

	internal static bool TryGetHistoricalStationInfo(
		string? stationCode,
		string? stationName,
		out (int PrefectureCode, int MunicipalityCode, string MunicipalityName, string StationName, int SubdivisionCode, string SubdivisionName) stationInfo)
	{
		if (int.TryParse(stationCode, NumberStyles.None, CultureInfo.InvariantCulture, out var code) &&
			CsvDictionary.AreaForecastLocalE_AreaInformationCity_PointSeismicIntensity.TryGetValue(code, out var info))
		{
			stationInfo = (info.PrefectureCode, info.MunicipalityCode, info.MunicipalityName, info.StationName, info.SubdivisionCode, info.SubdivisionName);
			return true;
		}

		var normalizedName = NormalizeStationName(stationName);
		if (normalizedName.Length > 0 && HistoricalStationInfoByName.TryGetValue(normalizedName, out stationInfo))
			return true;

		stationInfo = default;
		return false;
	}

	internal static Dictionary<int, JmaIntensity> GetMaximumSubdivisionIntensities(IEnumerable<(int SubdivisionCode, JmaIntensity Intensity)> observations)
		=> observations
			.Where(p => p.SubdivisionCode > 0 && p.Intensity is >= JmaIntensity.Int1 and <= JmaIntensity.Int7)
			.GroupBy(p => p.SubdivisionCode, p => p.Intensity)
			.ToDictionary(p => p.Key, p => p.Max());

	private static string NormalizeStationName(string? stationName)
		=> string.IsNullOrWhiteSpace(stationName)
			? string.Empty
			: stationName.Normalize(NormalizationForm.FormKC).Trim().TrimEnd('*').Trim();

	private static void SortItems(Location hypocenter, Dictionary<JmaIntensity, List<(Location Location, string Name)>> items)
	{
		foreach (var item in items)
			item.Value.Sort((a, b)
				=> (int)(Math.Sqrt(Math.Pow(b.Location.Latitude - hypocenter.Latitude, 2) + Math.Pow(b.Location.Longitude - hypocenter.Longitude, 2)) * 1000) -
				   (int)(Math.Sqrt(Math.Pow(a.Location.Latitude - hypocenter.Latitude, 2) + Math.Pow(a.Location.Longitude - hypocenter.Longitude, 2)) * 1000));
	}

	private bool _isHistoryShown;
	public bool IsHistoryShown
	{
		get => _isHistoryShown;
		set {
			SetProperty(ref _isHistoryShown, value);
			MapDisplayParameter = MapDisplayParameter with { Padding = new(MapDisplayParameter.Padding.Left, MapDisplayParameter.Padding.Top, value ? 240 : 0, MapDisplayParameter.Padding.Bottom) };
			Config.Earthquake.ShowHistory = value;
		}
	}

	private EarthquakeEvent? _currentEvent;
	public EarthquakeEvent? CurrentEvent
	{
		get => _currentEvent;
		set {
			if (_currentEvent == value)
				return;
			if (_currentEvent != null)
				_currentEvent.IsSelecting = false;
			SetProperty(ref _currentEvent, value);
			HistoricalWaveformImportStatus = null;
			OnPropertyChanged(nameof(CanImportHistoricalWaveforms));
			if (_currentEvent == null)
			{
				ResetView();
				return;
			}
			if (IsHistoricalDatabase && HistoricalEarthquakes.Contains(_currentEvent))
			{
				_currentEvent.IsSelecting = true;
				if (!_currentEvent.HasLocalEewArchive)
					_ = ProcessJmaEqdbAsync(_currentEvent.EventId);
				return;
			}
			if (!_currentEvent.IsSelecting)
				ProcessEarthquakeEvent(_currentEvent).ConfigureAwait(false);
			_currentEvent.IsSelecting = true;
		}
	}

	private HistoricalEarthquakeCollection HistoricalEarthquakeItems { get; } = [];
	public ObservableCollection<EarthquakeEvent> HistoricalEarthquakes => HistoricalEarthquakeItems;

	[ObservableProperty]
	public partial bool IsHistoricalDatabase { get; set; }
	partial void OnIsHistoricalDatabaseChanged(bool value)
		=> OnPropertyChanged(nameof(CanImportHistoricalWaveforms));

	public bool CanImportHistoricalWaveforms => IsHistoricalDatabase && CurrentEvent != null && HistoricalEarthquakes.Contains(CurrentEvent);

	[ObservableProperty]
	public partial bool IsHistoricalSearchLoading { get; set; }
	partial void OnIsHistoricalSearchLoadingChanged(bool value)
		=> OnPropertyChanged(nameof(IsOlderHistoricalSearchEnabled));

	[ObservableProperty]
	public partial string? HistoricalSearchError { get; set; }

	[ObservableProperty]
	public partial bool HistoricalSearchWasCancelled { get; set; }

	[ObservableProperty]
	public partial bool CanLoadOlderHistoricalEarthquakes { get; set; } = true;
	partial void OnCanLoadOlderHistoricalEarthquakesChanged(bool value)
		=> OnPropertyChanged(nameof(IsOlderHistoricalSearchEnabled));

	[ObservableProperty]
	public partial DateTimeOffset? HistoricalStartDate { get; set; } = DateTimeOffset.Now.Date.AddMonths(-3);

	[ObservableProperty]
	public partial DateTimeOffset? HistoricalEndDate { get; set; } = DateTimeOffset.Now.Date;

	public static IReadOnlyDictionary<JmaIntensity, LocalizedValue> HistoricalMinimumIntensityOptions { get; } = new Dictionary<JmaIntensity, LocalizedValue>
	{
		{ JmaIntensity.Unknown, LocalizedExtension.GetValue("HistoricalIntensityAll") },
		{ JmaIntensity.Int0, LocalizedExtension.GetValue("IntensityThemeLevel0") },
		{ JmaIntensity.Int1, LocalizedExtension.GetValue("IntensityThemeLevel1") },
		{ JmaIntensity.Int2, LocalizedExtension.GetValue("IntensityThemeLevel2") },
		{ JmaIntensity.Int3, LocalizedExtension.GetValue("IntensityThemeLevel3") },
		{ JmaIntensity.Int4, LocalizedExtension.GetValue("IntensityThemeLevel4") },
		{ JmaIntensity.Int5Lower, LocalizedExtension.GetValue("IntensityThemeLevel5Lower") },
		{ JmaIntensity.Int5Upper, LocalizedExtension.GetValue("IntensityThemeLevel5Upper") },
		{ JmaIntensity.Int6Lower, LocalizedExtension.GetValue("IntensityThemeLevel6Lower") },
		{ JmaIntensity.Int6Upper, LocalizedExtension.GetValue("IntensityThemeLevel6Upper") },
		{ JmaIntensity.Int7, LocalizedExtension.GetValue("IntensityThemeLevel7") },
	};
	public static IReadOnlyDictionary<int, LocalizedValue> HistoricalMinimumMagnitudeOptions { get; } =
		Enumerable.Range(0, 10).ToDictionary(
			magnitude => magnitude,
			magnitude => LocalizedExtension.GetValue(magnitude == 0 ? "HistoricalMagnitudeAll" : $"HistoricalMagnitude{magnitude}"));

	[ObservableProperty]
	public partial JmaIntensity HistoricalMinimumIntensity { get; set; } = JmaIntensity.Unknown;
	partial void OnHistoricalMinimumIntensityChanged(JmaIntensity value)
	{
		if (IsHistoricalDatabase && CurrentEvent != null && HistoricalEarthquakes.Contains(CurrentEvent) &&
			!MatchesHistoricalFilters(CurrentEvent, value, HistoricalMinimumMagnitude))
			CurrentEvent = null;
		OnPropertyChanged(nameof(DisplayedEarthquakes));
	}

	[ObservableProperty]
	public partial int HistoricalMinimumMagnitude { get; set; }
	partial void OnHistoricalMinimumMagnitudeChanged(int value)
	{
		if (IsHistoricalDatabase && CurrentEvent != null && HistoricalEarthquakes.Contains(CurrentEvent) &&
			!MatchesHistoricalFilters(CurrentEvent, HistoricalMinimumIntensity, value))
			CurrentEvent = null;
		OnPropertyChanged(nameof(DisplayedEarthquakes));
	}
	public static IReadOnlyDictionary<HistoricalReplayMode, LocalizedValue> HistoricalReplayModeOptions { get; } = new Dictionary<HistoricalReplayMode, LocalizedValue>
	{
		{ HistoricalReplayMode.StationWaveform, LocalizedExtension.GetValue("HistoricalStationWaveformMode") },
		{ HistoricalReplayMode.Standard, LocalizedExtension.GetValue("HistoricalStandardReplayMode") },
	};

	[ObservableProperty]
	public partial HistoricalReplayMode SelectedHistoricalReplayMode { get; set; } = HistoricalReplayMode.StationWaveform;

	[RelayCommand]
	private void ShowRealtimeEarthquakes()
	{
		if (CurrentEvent != null && HistoricalEarthquakes.Contains(CurrentEvent))
			CurrentEvent = null;
		IsHistoricalDatabase = false;
		OnPropertyChanged(nameof(DisplayedEarthquakes));
	}

	[RelayCommand]
	private async Task PlayHistoricalEarthquakeAsync(EarthquakeEvent? earthquake)
	{
		if (earthquake == null || !HistoricalEarthquakes.Contains(earthquake) || KyoshinMonitorSeries is not { } monitorSeries)
			return;

		IsHistoricalReplayLoading = true;
		try
		{
			var replayMode = earthquake.HasLocalEewArchive ? HistoricalReplayMode.Standard : SelectedHistoricalReplayMode;
			await monitorSeries.StartHistoricalReplayAsync(new HistoricalReplayHypocenter(
				earthquake.Time,
				earthquake.Place,
				earthquake.Location,
				earthquake.Magnitude > 0 ? earthquake.Magnitude : null,
				earthquake.Depth,
				earthquake.Intensity), replayMode);
		}
		finally
		{
			IsHistoricalReplayLoading = false;
		}
	}

	[ObservableProperty]
	public partial bool IsHistoricalReplayLoading { get; set; }

	[ObservableProperty]
	public partial string? HistoricalWaveformImportStatus { get; set; }

	[RelayCommand]
	private async Task ImportHistoricalWaveformsAsync()
	{
		const long maximumWaveformCsvFileBytes = 32 * 1024 * 1024;
		const long maximumWaveformCsvBytes = 500 * 1024 * 1024;
		if (!CanImportHistoricalWaveforms || CurrentEvent is not { } earthquake ||
			KyoshinEewViewerApp.TopLevelControl is not { } topLevel)
			return;

		var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
		{
			Title = LocalizedExtension.Get("HistoricalWaveformImportPickerTitle"),
			FileTypeFilter = [new FilePickerFileType("JMA station waveform CSV") { Patterns = ["*.csv"] }],
			AllowMultiple = true,
		});
		if (files is not { Count: > 0 })
			return;

		IsHistoricalReplayLoading = true;
		HistoricalWaveformImportStatus = null;
		var temporaryDirectory = Path.Combine(Path.GetTempPath(), $"kevi-waveforms-{Guid.NewGuid():N}");
		try
		{
			var hypocenter = new HistoricalReplayHypocenter(earthquake.Time, earthquake.Place, earthquake.Location,
				earthquake.Magnitude > 0 ? earthquake.Magnitude : null, earthquake.Depth, earthquake.Intensity);
			var paths = new List<string>(files.Count);
			long totalLength = 0;
			Directory.CreateDirectory(temporaryDirectory);
			foreach (var file in files)
			{
				var localPath = file.TryGetLocalPath();
				if (localPath == null)
				{
					// JMA waveform CSVs use the station code as their filename stem.
					// Keep that name intact inside a unique subdirectory instead of
					// replacing it with a GUID, which would make every SAF import look
					// like an unknown station.
					var providerName = string.IsNullOrWhiteSpace(file.Name) ? "waveform.csv" : file.Name;
					var fileName = Path.GetFileName(providerName.Replace('\\', '/'));
					if (string.IsNullOrWhiteSpace(fileName))
						fileName = "waveform.csv";
					var fileDirectory = Path.Combine(temporaryDirectory, Guid.NewGuid().ToString("N"));
					Directory.CreateDirectory(fileDirectory);
					localPath = Path.Combine(fileDirectory, fileName);
					await using var source = await file.OpenReadAsync();
					if (source.CanSeek &&
						(source.Length > maximumWaveformCsvFileBytes ||
						source.Length > maximumWaveformCsvBytes - totalLength))
						throw new InvalidDataException(
							"Selected waveform CSV files exceed the supported per-file or total import limit.");
					await using var target = new FileStream(
						localPath,
						FileMode.CreateNew,
						FileAccess.Write,
						FileShare.None,
						81920,
						FileOptions.Asynchronous | FileOptions.SequentialScan);
					var buffer = new byte[81920];
					while (true)
					{
						var read = await source.ReadAsync(buffer);
						if (read == 0)
							break;
						totalLength += read;
						if (totalLength > maximumWaveformCsvBytes)
							throw new InvalidDataException(
								$"Selected waveform CSV files exceed the {maximumWaveformCsvBytes / (1024 * 1024)} MB import limit.");
						await target.WriteAsync(buffer.AsMemory(0, read));
					}
				}
				else
				{
					var length = new FileInfo(localPath).Length;
					if (length > maximumWaveformCsvFileBytes ||
						length > maximumWaveformCsvBytes - totalLength)
						throw new InvalidDataException(
							"Selected waveform CSV files exceed the supported per-file or total import limit.");
					totalLength += length;
				}
				paths.Add(localPath);
			}
			var result = await _localWaveformImporter.ImportLocalCsvFilesAsync(hypocenter,
				paths.ToArray(), CancellationToken.None);
			HistoricalWaveformImportStatus = string.Format(CultureInfo.CurrentUICulture,
				LocalizedExtension.Get("HistoricalWaveformImportResult"), result.Imported, result.Duplicates, result.Rejected);
			if (result.Imported > 0)
			{
				SelectedHistoricalReplayMode = HistoricalReplayMode.StationWaveform;
				await PlayHistoricalEarthquakeAsync(earthquake);
			}
		}
		catch (Exception ex)
		{
			HistoricalWaveformImportStatus = string.Format(CultureInfo.CurrentUICulture,
				LocalizedExtension.Get("HistoricalWaveformImportFailed"), ex.Message);
		}
		finally
		{
			try
			{
				Directory.Delete(temporaryDirectory, true);
			}
			catch (IOException)
			{
				// Temporary waveform files are best-effort cleanup.
			}
			catch (UnauthorizedAccessException)
			{
				// Temporary waveform files are best-effort cleanup.
			}
			IsHistoricalReplayLoading = false;
		}
	}

	public bool HasLocalTohokuData => HistoricalReplayDataStore.Default.Contains(HistoricalReplayDataStore.EarthquakePath(HistoricalReplayDataStore.TohokuEventId)) &&
		HistoricalReplayDataStore.Default.Contains("20110311-tohoku/waveforms-v1.json.gz");

	[RelayCommand]
	private async Task PlayLocalTohokuAsync()
	{
		if (IsHistoricalSearchLoading || IsHistoricalReplayLoading)
			return;
		var data = await HistoricalReplayDataStore.Default.ReadAsync<JmaEqdbData>(
			HistoricalReplayDataStore.EarthquakePath(HistoricalReplayDataStore.TohokuEventId), CancellationToken.None);
		if (data?.Res?.HypoCenters?.FirstOrDefault(h => h.Id == HistoricalReplayDataStore.TohokuEventId) is not { } hypo ||
			!DateTime.TryParse(hypo.OccurrenceTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var origin))
			return;
		IsHistoricalDatabase = true;
		HistoricalStartDate = new DateTimeOffset(origin.Date, TimeSpan.FromHours(9));
		HistoricalEndDate = HistoricalStartDate;
		HistoricalMinimumIntensity = JmaIntensity.Unknown;
		HistoricalSearchError = null;
		var earthquake = HistoricalEarthquakes.FirstOrDefault(eq => eq.EventId == HistoricalReplayDataStore.TohokuEventId);
		if (earthquake == null)
		{
			earthquake = new EarthquakeEvent(HistoricalReplayDataStore.TohokuEventId)
			{
				Time = origin, UpdatedTime = origin, Place = hypo.Name, Location = hypo.Location,
				Magnitude = float.TryParse(hypo.Magnitude, NumberStyles.Float, CultureInfo.InvariantCulture, out var magnitude) ? magnitude : 0,
				Depth = hypo.DepthKm ?? -1, Intensity = hypo.MaxIntensity, IsDetailIntensityApplied = true,
				Comment = "出典: 気象庁 震度データベース",
			};
			HistoricalEarthquakeItems.Add(earthquake);
		}
		CurrentEvent = earthquake;
		SelectedHistoricalReplayMode = HistoricalReplayMode.StationWaveform;
		await PlayHistoricalEarthquakeAsync(earthquake);
	}

	[RelayCommand]
	private async Task ShowHistoricalDatabaseAsync()
	{
		if (CurrentEvent != null && !HistoricalEarthquakes.Contains(CurrentEvent))
			CurrentEvent = null;
		IsHistoricalDatabase = true;
		OnPropertyChanged(nameof(DisplayedEarthquakes));
		await SearchHistoricalEarthquakesAsync();
	}

	[RelayCommand]
	private async Task SearchHistoricalEarthquakesAsync()
		=> await SearchHistoricalEarthquakesCoreAsync(HistoricalStartDate, HistoricalEndDate, append: false);

	[RelayCommand]
	private void CancelHistoricalSearch()
		=> _historicalSearchCancellation?.Cancel();

	[RelayCommand]
	private void SetHistoricalRangeThreeMonths()
		=> SetHistoricalDateRange(3);

	[RelayCommand]
	private void SetHistoricalRangeOneYear()
		=> SetHistoricalDateRange(12);

	[RelayCommand]
	private void SetHistoricalRangeFiveYears()
		=> SetHistoricalDateRange(60);

	private void SetHistoricalDateRange(int months)
	{
		var end = DateTimeOffset.Now.Date;
		HistoricalStartDate = end.AddMonths(-months);
		HistoricalEndDate = end;
	}

	[RelayCommand]
	private async Task SearchOlderEarthquakesAsync()
	{
		if (IsHistoricalSearchLoading || !CanLoadOlderHistoricalEarthquakes || HistoricalEarthquakes.Count == 0)
			return;

		var oldestEarthquake = HistoricalEarthquakes.MinBy(e => e.Time);
		if (oldestEarthquake == null)
			return;

		var earliestDate = new DateTimeOffset(1919, 1, 1, 0, 0, 0, TimeSpan.Zero);
		var olderEnd = oldestEarthquake.Time.Date.AddDays(-1);
		if (olderEnd < earliestDate.Date)
		{
			CanLoadOlderHistoricalEarthquakes = false;
			return;
		}

		while (olderEnd >= earliestDate.Date)
		{
			var olderStart = olderEnd.AddMonths(-1);
			if (olderStart < earliestDate.Date)
				olderStart = earliestDate.Date;

			var previousCount = HistoricalEarthquakes.Count;
			await SearchHistoricalEarthquakesCoreAsync(new DateTimeOffset(olderStart, TimeSpan.Zero), new DateTimeOffset(olderEnd, TimeSpan.Zero), append: true);
			if (HistoricalSearchWasCancelled || HistoricalEarthquakes.Count > previousCount || HistoricalSearchError != null)
				return;
			if (olderStart == earliestDate.Date)
			{
				CanLoadOlderHistoricalEarthquakes = false;
				return;
			}
			olderEnd = olderStart.AddDays(-1);
		}
	}

	public IEnumerable<EarthquakeEvent> DisplayedEarthquakes
		=> IsHistoricalDatabase
			? HistoricalEarthquakes.Where(e => MatchesHistoricalFilters(e, HistoricalMinimumIntensity, HistoricalMinimumMagnitude))
			: Service.Earthquakes;

	internal static bool MatchesHistoricalFilters(EarthquakeEvent earthquake, JmaIntensity minimumIntensity, int minimumMagnitude)
		=> MatchesHistoricalIntensity(earthquake, minimumIntensity) && MatchesHistoricalMagnitude(earthquake, minimumMagnitude);

	internal static bool MatchesHistoricalMagnitude(EarthquakeEvent earthquake, int minimumMagnitude)
		=> minimumMagnitude <= 0 || (earthquake.Magnitude > 0 && earthquake.Magnitude >= minimumMagnitude);

	internal static bool MatchesHistoricalIntensity(EarthquakeEvent earthquake, JmaIntensity minimumIntensity)
		=> minimumIntensity == JmaIntensity.Unknown ||
			(earthquake.Intensity != JmaIntensity.Unknown && GetIntensityOrder(earthquake.Intensity) >= GetIntensityOrder(minimumIntensity));

	internal static EarthquakeEvent? CreateLocalEewEarthquake(StoredHistoricalData<JmaEewArchive> stored)
	{
		var reports = stored.Data.Reports.OrderBy(report => report.ReceiveTime).ThenBy(report => report.SerialNo).ToArray();
		var eventId = reports.FirstOrDefault()?.Id;
		if (reports.Length == 0 || string.IsNullOrWhiteSpace(eventId))
			return null;
		var envelope = stored.Earthquake;
		return new EarthquakeEvent(eventId)
		{
			Time = envelope.OccurrenceTime,
			UpdatedTime = reports[^1].ReceiveTime,
			Place = envelope.Place,
			Location = envelope.Location,
			Magnitude = envelope.Magnitude ?? 0,
			Depth = envelope.Depth,
			Intensity = envelope.Intensity,
			IsHypocenterOnly = true,
			HasLocalEewArchive = true,
			Comment = "出典: ローカル緊急地震速報アーカイブ",
		};
	}

	internal static string? GetJmaEqdbMinimumIntensityCode(JmaIntensity minimumIntensity)
		=> minimumIntensity switch
		{
			JmaIntensity.Int1 => "1",
			JmaIntensity.Int2 => "2",
			JmaIntensity.Int3 => "3",
			JmaIntensity.Int4 => "4",
			JmaIntensity.Int5Lower => "A",
			JmaIntensity.Int5Upper => "B",
			JmaIntensity.Int6Lower => "C",
			JmaIntensity.Int6Upper => "D",
			JmaIntensity.Int7 => "7",
			_ => null,
		};

	internal static IReadOnlyList<(DateTime Start, DateTime End)> SplitHistoricalRangeByMonth(DateTime rangeStart, DateTime rangeEnd)
		=> SplitHistoricalRangeByMonths(rangeStart, rangeEnd, 1);

	internal static IReadOnlyList<(DateTime Start, DateTime End)> SplitHistoricalRangeByMonths(DateTime rangeStart, DateTime rangeEnd, int monthsPerRange)
	{
		if (rangeEnd < rangeStart || monthsPerRange < 1)
			return [];

		var ranges = new List<(DateTime Start, DateTime End)>();
		var segmentStart = rangeStart;
		while (segmentStart <= rangeEnd)
		{
			var segmentEnd = new DateTime(segmentStart.Year, segmentStart.Month, 1).AddMonths(monthsPerRange).AddMinutes(-1);
			if (segmentEnd > rangeEnd)
				segmentEnd = rangeEnd;
			ranges.Add((segmentStart, segmentEnd));
			segmentStart = segmentEnd.AddMinutes(1);
		}
		return ranges;
	}

	public bool IsOlderHistoricalSearchEnabled
		=> CanLoadOlderHistoricalEarthquakes && !IsHistoricalSearchLoading;

	private async Task SearchHistoricalEarthquakesCoreAsync(DateTimeOffset? startDate, DateTimeOffset? endDate, bool append)
	{
		if (IsHistoricalSearchLoading)
			return;
		HistoricalSearchWasCancelled = false;

		if (startDate is not { } start || endDate is not { } end)
		{
			HistoricalSearchError = LocalizedExtension.Get("HistoricalDateRangeRequired");
			return;
		}
		if (start.Date > end.Date)
		{
			HistoricalSearchError = LocalizedExtension.Get("HistoricalDateRangeInvalid");
			return;
		}

		var latestAvailableDate = DateTimeOffset.Now.Date.AddDays(-2);
		var queryEndDate = end.Date > latestAvailableDate ? latestAvailableDate : end.Date;

		IsHistoricalDatabase = true;
		HistoricalSearchWasCancelled = false;
		HistoricalSearchError = null;
		IsHistoricalSearchLoading = true;
		using var cancellationSource = new CancellationTokenSource();
		_historicalSearchCancellation = cancellationSource;
		var cancellationToken = cancellationSource.Token;

		try
		{
			var results = new List<JsonElement>();
			var wasCapped = 0;
			var minimumIntensityCode = GetJmaEqdbMinimumIntensityCode(HistoricalMinimumIntensity);
			Exception? remoteFailure = null;
			using var requestSemaphore = new SemaphoreSlim(6);
			if (start.Date <= queryEndDate)
			{
				var queryEnd = queryEndDate.AddDays(1).AddMinutes(-1);
				// Keep requests bounded so broad searches do not wait for an oversized request
				// to hit the database cap before splitting it.
				var initialRanges = minimumIntensityCode == null
					? SplitHistoricalRangeByMonth(start.Date, queryEnd)
					: SplitHistoricalRangeByMonths(start.Date, queryEnd, 3);
				try
				{
					await Task.Run(async () =>
						await Task.WhenAll(initialRanges.Select(range => FetchHistoricalRangeAsync(range.Start, range.End, cancellationToken))), cancellationToken);
					cancellationToken.ThrowIfCancellationRequested();
				}
				catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
				{
					throw;
				}
				catch (Exception ex)
				{
					remoteFailure = ex;
					Logger.LogWarning(ex, "気象庁震度データベースの検索に失敗しました");
				}
			}
			var localArchives = await HistoricalReplayDataStore.Default.ReadRealtimeEewArchivesAsync(
				start.Date, end.Date.AddDays(1).AddTicks(-1), cancellationToken);
			if (remoteFailure != null && localArchives.Length == 0 && results.Count == 0)
				throw remoteFailure;

			var existingIds = append
				? HistoricalEarthquakes.Select(e => e.EventId).ToHashSet(StringComparer.Ordinal)
				: new HashSet<string>(StringComparer.Ordinal);
			var (addedEarthquakes, addedCount) = await Task.Run(() =>
			{
				var orderedResults = results
					.Select(item => (Item: item, Time: item.TryGetProperty("ot", out var timeValue) && DateTime.TryParse(timeValue.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : DateTime.MinValue))
					.OrderByDescending(item => item.Time);
				var earthquakes = new List<EarthquakeEvent>();
				var count = 0;
				foreach (var (item, time) in orderedResults)
				{
					if ((count & 0xff) == 0)
						cancellationToken.ThrowIfCancellationRequested();

					var eventId = item.TryGetProperty("id", out var idValue) ? idValue.GetString() : null;
					if (string.IsNullOrEmpty(eventId) || time == DateTime.MinValue || !existingIds.Add(eventId))
						continue;

					var eq = new EarthquakeEvent(eventId)
					{
						Time = time,
						UpdatedTime = time,
						Place = item.TryGetProperty("name", out var nameValue) ? nameValue.GetString() : null,
						Intensity = item.TryGetProperty("maxI", out var intensityValue) ? intensityValue.GetString()?.ToJmaIntensity() ?? JmaIntensity.Unknown : JmaIntensity.Unknown,
						Depth = item.TryGetProperty("dep", out var depthValue) && int.TryParse(depthValue.GetString()?.Replace(" km", "", StringComparison.Ordinal), out var depth) ? depth : -1,
						Comment = "出典: 気象庁 震度データベース",
						IsDetailIntensityApplied = true,
					};
					if (item.TryGetProperty("lat", out var latValue) && item.TryGetProperty("lon", out var lonValue) &&
						float.TryParse(latValue.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var latitude) &&
						float.TryParse(lonValue.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var longitude))
						eq.Location = new Location(latitude, longitude);
					if (item.TryGetProperty("mag", out var magnitudeValue))
					{
						var magnitudeText = magnitudeValue.GetString();
						if (float.TryParse(magnitudeText, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var magnitude))
							eq.Magnitude = magnitude;
						else
							eq.MagnitudeAlternativeText = magnitudeText;
					}
					earthquakes.Add(eq);
					count++;
				}
				foreach (var stored in localArchives)
				{
					if ((count & 0xff) == 0)
						cancellationToken.ThrowIfCancellationRequested();
					if (CreateLocalEewEarthquake(stored) is not { } earthquake || !existingIds.Add(earthquake.EventId))
						continue;
					earthquakes.Add(earthquake);
					count++;
				}
				earthquakes.Sort((left, right) => right.Time.CompareTo(left.Time));
				return (earthquakes, count);
			}, cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();
			if (addedCount == 0)
			{
				if (append)
				{
					if (start.Date == new DateTime(1919, 1, 1))
						CanLoadOlderHistoricalEarthquakes = false;
					return;
				}
				throw new InvalidOperationException(LocalizedExtension.Get("HistoricalSearchNoResults"));
			}
			if (!append)
			{
				if (CurrentEvent != null && HistoricalEarthquakes.Contains(CurrentEvent))
					CurrentEvent = null;
				HistoricalEarthquakes.Clear();
				CanLoadOlderHistoricalEarthquakes = true;
			}
			HistoricalEarthquakeItems.AddRange(addedEarthquakes);
			if (append && wasCapped == 0 && start.Date == new DateTime(1919, 1, 1))
				CanLoadOlderHistoricalEarthquakes = false;

			async Task FetchHistoricalRangeAsync(DateTime rangeStart, DateTime rangeEnd, CancellationToken token)
			{
				token.ThrowIfCancellationRequested();
				var cacheKey = new HistoricalRangeCacheKey(rangeStart, rangeEnd, minimumIntensityCode);
				if (TryGetHistoricalRangeCache(cacheKey, out var cachedResults))
				{
					token.ThrowIfCancellationRequested();
					lock (results)
						results.AddRange(cachedResults);
					return;
				}

				bool isCapped;
				await requestSemaphore.WaitAsync(token).ConfigureAwait(false);
				try
				{
					using var content = new MultipartFormDataContent
					{
						{ new StringContent("search"), "mode" },
						{ new StringContent(rangeStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), "dateTimeF[]" },
						{ new StringContent(rangeStart.ToString("HH:mm", CultureInfo.InvariantCulture)), "dateTimeF[]" },
						{ new StringContent(rangeEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), "dateTimeT[]" },
						{ new StringContent(rangeEnd.ToString("HH:mm", CultureInfo.InvariantCulture)), "dateTimeT[]" },
						{ new StringContent("S0"), "Sort" },
					};
					if (minimumIntensityCode is { } filterCode)
						content.Add(new StringContent(filterCode), "maxInt");

					using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
					requestTimeout.CancelAfter(TimeSpan.FromSeconds(20));
					using var response = await HistoricalHttpClient.PostAsync(EqdbApiUri, content, requestTimeout.Token).ConfigureAwait(false);
					if (!response.IsSuccessStatusCode)
						throw new HttpRequestException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");

					await using var stream = await response.Content.ReadAsStreamAsync(requestTimeout.Token).ConfigureAwait(false);
					using var document = await JsonDocument.ParseAsync(stream, cancellationToken: requestTimeout.Token).ConfigureAwait(false);
					var root = document.RootElement;
					var result = root.GetProperty("res");
					if (result.ValueKind == JsonValueKind.String)
						return;
					if (result.ValueKind != JsonValueKind.Array)
						throw new InvalidOperationException(LocalizedExtension.Get("HistoricalSearchInvalidResponse"));

					isCapped = root.TryGetProperty("str", out var messages) && messages.ValueKind == JsonValueKind.Array &&
						messages.EnumerateArray().Any(message => message.GetString()?.Contains("上限を超えました", StringComparison.Ordinal) == true);
					if (isCapped)
						Interlocked.Exchange(ref wasCapped, 1);
					else
					{
						var rangeResults = result.EnumerateArray().Select(item => item.Clone()).ToArray();
						StoreHistoricalRangeCache(cacheKey, rangeResults);
						lock (results)
							results.AddRange(rangeResults);
					}
				}
				finally
				{
					requestSemaphore.Release();
				}

				if (isCapped)
				{
					if (rangeEnd - rangeStart <= TimeSpan.FromMinutes(1))
						throw new InvalidOperationException(LocalizedExtension.Get("HistoricalSearchInvalidResponse"));

					var midpoint = new DateTime(rangeStart.Ticks + ((rangeEnd.Ticks - rangeStart.Ticks) / 2), rangeStart.Kind);
					midpoint = new DateTime(midpoint.Ticks - midpoint.Ticks % TimeSpan.TicksPerMinute, midpoint.Kind);
					await Task.WhenAll(
						FetchHistoricalRangeAsync(rangeStart, midpoint, token),
						FetchHistoricalRangeAsync(midpoint.AddMinutes(1), rangeEnd, token)).ConfigureAwait(false);
					return;
				}
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			HistoricalSearchWasCancelled = true;
		}
		catch (Exception ex)
		{
			HistoricalSearchError = string.Format(CultureInfo.CurrentUICulture, LocalizedExtension.Get("HistoricalSearchFailed"), ex.Message);
			Logger.LogWarning(ex, "気象庁震度データベースの検索に失敗しました");
		}
		finally
		{
			if (ReferenceEquals(_historicalSearchCancellation, cancellationSource))
				_historicalSearchCancellation = null;
			IsHistoricalSearchLoading = false;
		}
	}

	private static bool TryGetHistoricalRangeCache(HistoricalRangeCacheKey key, out JsonElement[] results)
	{
		lock (HistoricalRangeCacheLock)
		{
			if (HistoricalRangeCache.TryGetValue(key, out var cached) && DateTime.UtcNow - cached.FetchedAt < TimeSpan.FromMinutes(10))
			{
				results = cached.Results;
				return true;
			}
			HistoricalRangeCache.Remove(key);
		}
		results = [];
		return false;
	}

	private static void StoreHistoricalRangeCache(HistoricalRangeCacheKey key, JsonElement[] results)
	{
		lock (HistoricalRangeCacheLock)
		{
			foreach (var expiredKey in HistoricalRangeCache.Where(p => DateTime.UtcNow - p.Value.FetchedAt >= TimeSpan.FromMinutes(10)).Select(p => p.Key).ToArray())
				HistoricalRangeCache.Remove(expiredKey);
			if (HistoricalRangeCache.Count >= 256 && !HistoricalRangeCache.ContainsKey(key))
				HistoricalRangeCache.Remove(HistoricalRangeCache.Keys.First());
			HistoricalRangeCache[key] = (DateTime.UtcNow, results);
		}
	}

	private sealed class HistoricalEarthquakeCollection : ObservableCollection<EarthquakeEvent>
	{
		public void AddRange(IEnumerable<EarthquakeEvent> earthquakes)
		{
			var added = false;
			foreach (var earthquake in earthquakes)
			{
				Items.Add(earthquake);
				added = true;
			}
			if (!added)
				return;

			OnPropertyChanged(new(nameof(Count)));
			OnPropertyChanged(new("Item[]"));
			OnCollectionChanged(new(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
		}
	}

	[ObservableProperty]
	public partial JmaIntensity[]? RemarksIntensities { get; set; }

	[ObservableProperty]
	public partial string? TelegramProcessError { get; set; }


	[ObservableProperty]
	public partial ObservationIntensityGroup[]? ObservationIntensityGroups { get; set; }

	[ObservableProperty]
	public partial bool IsLoading { get; set; } = true;

	[ObservableProperty]
	public partial bool IsFault { get; set; } = false;

	[ObservableProperty]
	public partial string SourceString { get; set; } = "不明";

	private void RegisterSystemWorkflows()
	{
		// 地震情報更新通知のSystemWorkflow
		var updateWorkflow = new WorkflowsNamespace.Workflow
		{
			Name = "System: 地震情報更新通知",
			Trigger = new EarthquakeInformationTrigger
			{
				Intensity = JmaIntensity.Unknown,
				IsIntensityChangeOnly = false,
				EnableSokuhou = true,
				EnableEpicenter = true,
				EnableDetail = true,
				EnableUpdateEpicenter = true,
				EnableTsunami = true,
				EnableLpgm = true
			},
			Actions = new MultipleAction
			{
				ChildActions =
				{
					new ChildAction
					{
						Action = new SendNotificationAction
						{
							Title = EarthquakeNotificationTemplates.NotificationTitle,
							TemplateText = EarthquakeNotificationTemplates.NotificationMessage
						}
					}
				}
			}
		};

		Config.ObservePropertyChanged(x => x.Notification, x => x.GotEq)
			.Subscribe(enabled => updateWorkflow.Enabled = enabled);

		WorkflowService.SystemWorkflows.Add(updateWorkflow);

		// 地震情報更新時のタブ切り替えSystemWorkflow
		var switchWorkflow = new WorkflowsNamespace.Workflow
		{
			Name = "System: 地震情報更新時タブ切り替え",
			Trigger = new EarthquakeInformationTrigger
			{
				Intensity = JmaIntensity.Unknown,
				IsIntensityChangeOnly = false,
				EnableSokuhou = true,
				EnableEpicenter = true,
				EnableDetail = true,
				EnableUpdateEpicenter = true,
				EnableTsunami = true,
				EnableLpgm = true
			},
			Actions = new MultipleAction
			{
				ChildActions =
				{
					new ChildAction { Action = new SwitchTabAction() }
				}
			}
		};

		Config.ObservePropertyChanged(x => x.Earthquake, x => x.SwitchAtUpdate)
			.Subscribe(enabled => switchWorkflow.Enabled = enabled);

		WorkflowService.SystemWorkflows.Add(switchWorkflow);
	}

	public void OpenTimetableWindow()
	{
		if (_control == null)
			return;

		var timeTables = new List<EarthquakeTimetable>();

		foreach (var g in Service.Earthquakes.GroupBy(eq => eq.Time.Date).OrderBy(g => g.Key))
		{
			var tables = new List<EarthquakeTimetableEntry>();
			foreach (var b in g.GroupBy(eq => eq.Time.Hour).OrderBy(b => b.Key))
				tables.Add(new EarthquakeTimetableEntry(b.First().Time, b.OrderBy(eq => eq.Time).Where(eq => !eq.IsCancelled && !eq.IsVolcano && eq.IsDetailIntensityApplied).ToArray()));

			// 抜けている時間があれば空の配列を突っ込む
			for (var i = 0; i < 24; i++)
			{
				if (!tables.Any(t => t.Time.Hour == i))
				{
					var time = new DateTime(g.Key.Year, g.Key.Month, g.Key.Day, i, 0, 0);
					if (time <= DateTime.Now)
						tables.Add(new EarthquakeTimetableEntry(time, []));
				}
			}

			if (tables.Count > 0)
				timeTables.Add(new EarthquakeTimetable(g.Key, tables.OrderBy(t => t.Time).ToArray()));
		}


		var window = new EarthquakeTimetableWindow
		{
			Timetables = timeTables.ToArray(),
		};
		if (KyoshinEewViewerApp.TopLevelControl is Window w)
			window.ShowDialog(w);
	}
}
