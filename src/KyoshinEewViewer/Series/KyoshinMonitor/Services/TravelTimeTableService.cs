using Avalonia.Platform;
using MessagePack;
using System;
using System.Collections.Immutable;
using System.Linq;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

public static class TravelTimeTableService
{
	public static bool IsInitialized => TimeTable != null;
	private static TravelTimeTableItem[]? TimeTable { get; set; }
	private static int[]? AvailableDepths { get; set; }

	public static (double? pDistance, double? sDistance) CalcDistance(DateTime occurranceTime, DateTime currentTime, int depth)
	{
		if (TimeTable == null)
			throw new InvalidOperationException("走時表の初期化が行われていません");
		if (depth < 0)
			return (null, null);
		var availableDepths = AvailableDepths ?? TimeTable.Select(t => t.Depth).Distinct().ToArray();
		if (availableDepths.Length == 0)
			return (null, null);
		if (!availableDepths.Contains(depth))
			depth = availableDepths.MinBy(d => Math.Abs(d - depth));
		var elapsedTime = (currentTime - occurranceTime).TotalMilliseconds;
		if (elapsedTime <= 0)
			return (null, null);

		double? pDistance = null;
		double? sDistance = null;

		TravelTimeTableItem? lastItem = null;
		foreach (var item in TimeTable) // P
		{
			if (item.Depth != depth)
				continue;
			if (item.PTime > elapsedTime)
			{
				if (lastItem == null)
					break;
				// 時間での割合を計算
				var magn = (elapsedTime - lastItem.PTime) / (item.PTime - lastItem.PTime);
				pDistance = magn * (item.Distance - lastItem.Distance) + lastItem.Distance;
				break;
			}
			lastItem = item;
		}
		lastItem = null;
		foreach (var item in TimeTable) // S
		{
			if (item.Depth != depth)
				continue;
			if (item.STime > elapsedTime)
			{
				if (lastItem == null)
					break;
				// 時間での割合を計算
				var magn = (elapsedTime - lastItem.STime) / (item.STime - lastItem.STime);
				sDistance = magn * (item.Distance - lastItem.Distance) + lastItem.Distance;
				break;
			}
			lastItem = item;
		}
		return (pDistance, sDistance);
	}

	public static TimeSpan GetPropagationDuration(int depth)
	{
		if (TimeTable == null)
			return TimeSpan.FromMinutes(3);

		var availableDepths = AvailableDepths ?? TimeTable.Select(t => t.Depth).Distinct().ToArray();
		if (availableDepths.Length == 0)
			return TimeSpan.FromMinutes(3);

		if (depth < 0 || !availableDepths.Contains(depth))
			depth = availableDepths.MinBy(d => Math.Abs(d - depth));

		var maxTravelTimeMilliseconds = TimeTable
			.Where(item => item.Depth == depth)
			.Select(item => Math.Max(item.PTime, item.STime))
			.DefaultIfEmpty(180_000)
			.Max();
		return TimeSpan.FromMilliseconds(Math.Clamp(maxTravelTimeMilliseconds, 60_000, 600_000));
	}

	public static void Initialize()
	{
		using var stream = AssetLoader.Open(new Uri("avares://KyoshinEewViewer/Assets/tjma2001.mpk.lz4", UriKind.Absolute)) ?? throw new Exception("走時表が読み込めません");
		TimeTable = MessagePackSerializer.Deserialize<ImmutableArray<TravelTimeTableItem>>(
			stream,
			MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray)
		).ToArray();
		AvailableDepths = TimeTable.Select(t => t.Depth).Distinct().ToArray();
	}
}

[MessagePackObject]
public class TravelTimeTableItem(int pTime, int sTime, int depth, int distance)
{
	[Key(0)]
	public int PTime { get; } = pTime;

	[Key(1)]
	public int STime { get; } = sTime;

	[Key(2)]
	public int Depth { get; } = depth;

	[Key(3)]
	public int Distance { get; } = distance;
}
