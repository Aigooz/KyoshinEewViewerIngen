using KyoshinEewViewer.Core.Models.EarthquakeReplay;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinMonitorLib;
using Microsoft.Extensions.Logging.Abstractions;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class RealtimeEewArchiveRecorderTests : IDisposable
{
	private readonly string _directory = Path.Combine(Path.GetTempPath(), "kevi-realtime-eew-" + Guid.NewGuid().ToString("N"));
	private HistoricalReplayDataStore Store => new(_directory);

	[Fact]
	public async Task SavesAllReportsWithoutSameMinuteOverwrites()
	{
		var first = Report("20261128010101", new(2026, 11, 28, 1, 1, 1), 1, "千葉県");
		var second = Report("20261128010130", new(2026, 11, 28, 1, 1, 30), 1, "茨城県");
		var recorder = new RealtimeEewArchiveRecorder(NullLogger<RealtimeEewArchiveRecorder>.Instance, Store);

		recorder.Record(first.ReceiveTime, first, false);
		recorder.Record(second.ReceiveTime, second, false);
		await recorder.FlushAsync();

		var archives = await Store.ReadRealtimeEewArchivesAsync(DateTime.MinValue, DateTime.MaxValue, CancellationToken.None);
		Assert.Equal(2, archives.Length);
		Assert.Contains(archives, archive => archive.Data.Reports.Single().Id == first.Id);
		Assert.Contains(archives, archive => archive.Data.Reports.Single().Id == second.Id);
		await recorder.DisposeAsync();
	}

	[Fact]
	public async Task PreservesEarlierReportsWhenHypocenterIsRefined()
	{
		var first = Report("20261128010203", new(2026, 11, 28, 1, 2, 3), 1, "石川県");
		var second = first with
		{
			ReceiveTime = first.ReceiveTime.AddSeconds(10),
			SerialNo = 2,
			Hypocenter = first.Hypocenter! with
			{
				OccurrenceTime = first.Hypocenter.OccurrenceTime.AddSeconds(2),
				Magnitude = 6.2f,
				Depth = 12,
			},
		};
		var recorder = new RealtimeEewArchiveRecorder(NullLogger<RealtimeEewArchiveRecorder>.Instance, Store);

		recorder.Record(first.ReceiveTime, first, false);
		recorder.Record(second.ReceiveTime, second, false);
		await recorder.FlushAsync();
		var archive = Assert.Single(await Store.ReadRealtimeEewArchivesAsync(DateTime.MinValue, DateTime.MaxValue, CancellationToken.None));

		Assert.Equal(2, archive.Data.Reports.Length);
		Assert.Equal(first.Hypocenter.OccurrenceTime, archive.Earthquake.OccurrenceTime);
		Assert.Equal(5.5f, archive.Earthquake.Magnitude);
		await recorder.DisposeAsync();
	}

	[Fact]
	public async Task DeduplicatesSameTelegramAndKeepsWarningAndCancellationTypes()
	{
		var report = Report("20261128010304", new(2026, 11, 28, 1, 3, 4), 1, "宮城県");
		var recorder = new RealtimeEewArchiveRecorder(NullLogger<RealtimeEewArchiveRecorder>.Instance, Store);

		recorder.Record(report.ReceiveTime, report, false);
		recorder.Record(report.ReceiveTime, report, false);
		recorder.Record(report.ReceiveTime.AddSeconds(1), report with { IsWarning = true, WarningAreas = new() { DisplaySource = "test", SerialNo = 1, Codes = [1], Names = ["Area"], IsWarningTelegram = true } }, true);
		recorder.Record(report.ReceiveTime.AddSeconds(2), report with { IsCancelled = true, IsTrueCancelled = true }, false);
		await recorder.FlushAsync();

		var archive = Assert.Single(await Store.ReadRealtimeEewArchivesAsync(DateTime.MinValue, DateTime.MaxValue, CancellationToken.None));
		Assert.Equal(3, archive.Data.Reports.Length);
		Assert.False(archive.Data.Reports[0].IsWarningTelegram);
		Assert.True(archive.Data.Reports[1].IsWarningTelegram);
		Assert.True(archive.Data.Reports[2].IsCancelled);
		await recorder.DisposeAsync();
	}

	[Fact]
	public async Task CanReadRealtimeArchiveByEventIdAndHypocenter()
	{
		var report = Report("20261128010405", new(2026, 11, 28, 1, 4, 5), 1, "北海道");
		var recorder = new RealtimeEewArchiveRecorder(NullLogger<RealtimeEewArchiveRecorder>.Instance, Store);
		recorder.Record(report.ReceiveTime, report, false);
		await recorder.FlushAsync();
		var hypocenter = new HistoricalReplayHypocenter(
			report.Hypocenter!.OccurrenceTime,
			report.Hypocenter.Place,
			report.Hypocenter.Location,
			report.Hypocenter.Magnitude,
			report.Hypocenter.Depth,
			report.MaxIntensity);

		Assert.Equal(report.Id, (await Store.ReadRealtimeEewArchiveAsync(report.Id, CancellationToken.None))!.Reports[0].Id);
		Assert.Equal(report.Id, (await Store.ReadRealtimeEewArchiveAsync(hypocenter, CancellationToken.None))!.Reports[0].Id);
		await recorder.DisposeAsync();
	}

	[Fact]
	public async Task ReplayDataRoundTripsWarningAndCancellationTypes()
	{
		var data = new ReplayData[]
		{
			new KEViJsonReplayData { Time = new(2026, 11, 28, 1, 5, 1), Type = KEViJsonReplayData.JsonType.Eew, Json = "{}" },
			new KEViJsonReplayData { Time = new(2026, 11, 28, 1, 5, 2), Type = KEViJsonReplayData.JsonType.EewWarning, Json = "{}" },
			new KEViJsonReplayData { Time = new(2026, 11, 28, 1, 5, 3), Type = KEViJsonReplayData.JsonType.EewCancelled, Json = "{}" },
			new KEViJsonReplayData { Time = new(2026, 11, 28, 1, 5, 4), Type = KEViJsonReplayData.JsonType.EewWarningCancelled, Json = "{}" },
		};
		using var stream = new MemoryStream();
		var replayFile = new KyoshinReplayFileReader(stream);
		await replayFile.WriteHeader(new()
		{
			SoftwareName = "test",
			StartTime = data[0].Time,
			EndTime = data[^1].Time,
		});
		await replayFile.WriteData(data, ReplayFileCompressionMode.MessagePackCSharpLz4BlockArray);
		stream.Position = 0;
		var restoredFile = new KyoshinReplayFileReader(stream);
		_ = await restoredFile.ReadHeader();
		var restored = await restoredFile.ReadData(ReplayFileCompressionMode.MessagePackCSharpLz4BlockArray);

		Assert.Equal(
			data.Select(item => ((KEViJsonReplayData)item).Type),
			restored.Select(item => ((KEViJsonReplayData)item).Type));
	}

	[Fact]
	public async Task ReplayFileCanBeReadFromNonSeekableSafLikeStream()
	{
		var data = new ReplayData[]
		{
			new KEViJsonReplayData
			{
				Time = new(2026, 11, 28, 1, 6, 1),
				Type = KEViJsonReplayData.JsonType.Eew,
				Json = "{}",
			},
		};
		using var writable = new MemoryStream();
		var writer = new KyoshinReplayFileReader(writable);
		await writer.WriteHeader(new()
		{
			SoftwareName = "saf-test",
			StartTime = data[0].Time,
			EndTime = data[0].Time,
			CompressionMode = ReplayFileCompressionMode.MessagePackCSharpLz4BlockArray,
		});
		await writer.WriteData(data, ReplayFileCompressionMode.MessagePackCSharpLz4BlockArray);

		using var stream = new NonSeekableReadStream(writable.ToArray());
		using var reader = new KyoshinReplayFileReader(stream);
		var header = await reader.ReadHeader();
		var restored = await reader.ReadData(header.CompressionMode);

		Assert.Equal("saf-test", header.SoftwareName);
		Assert.Single(restored);
	}

	private static Eew Report(string id, DateTime origin, int serial, string place)
		=> new()
		{
			Id = id,
			Source = EewSource.Dmdata,
			DisplaySource = "test",
			ReceiveTime = origin.AddSeconds(3),
			SerialNo = serial,
			IsFinal = false,
			IsWarning = false,
			MaxIntensity = JmaIntensity.Int4,
			Hypocenter = new()
			{
				OccurrenceTime = origin,
				Place = place,
				Location = new Location(35, 140),
				Magnitude = 5.5f,
				Depth = 10,
				IsTemporary = false,
			},
		};

	public void Dispose()
	{
		var path = Path.GetFullPath(_directory);
		if (path.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && Directory.Exists(path))
			Directory.Delete(path, recursive: true);
	}

	private sealed class NonSeekableReadStream(byte[] buffer) : Stream
	{
		private readonly MemoryStream _inner = new(buffer, writable: false);

		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();
		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override int Read(byte[] destination, int offset, int count)
			=> _inner.Read(destination, offset, count);
		public override ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
			=> _inner.ReadAsync(destination, cancellationToken);
		public override long Seek(long offset, SeekOrigin origin)
			=> throw new NotSupportedException();
		public override void Flush() { }
		public override void SetLength(long value)
			=> throw new NotSupportedException();
		public override void Write(byte[] source, int offset, int count)
			=> throw new NotSupportedException();

		protected override void Dispose(bool disposing)
		{
			if (disposing)
				_inner.Dispose();
			base.Dispose(disposing);
		}
	}
}
