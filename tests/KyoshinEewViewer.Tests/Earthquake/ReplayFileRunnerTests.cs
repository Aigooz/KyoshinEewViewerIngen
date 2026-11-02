using KyoshinEewViewer.Core.Models.EarthquakeReplay;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class ReplayFileRunnerTests
{
	[Fact]
	public async Task PlaybackCanRestartAfterItFinishes()
	{
		var start = DateTime.UtcNow;
		var runner = new ReplayFileRunner([
			new KyoshinMonitorImageReplayData { Time = start },
			new KyoshinMonitorImageReplayData { Time = start.AddSeconds(1) },
		]) { SpeedMultiplier = 30 };
		var frames = new System.Collections.Concurrent.ConcurrentQueue<DateTime>();
		var firstFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var secondFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var finishCount = 0;
		runner.DataArrived += (time, _) => frames.Enqueue(time);
		runner.Finished += _ =>
		{
			if (Interlocked.Increment(ref finishCount) == 1)
				firstFinish.TrySetResult();
			else
				secondFinish.TrySetResult();
		};

		runner.Start();
		await firstFinish.Task.WaitAsync(TimeSpan.FromSeconds(3));
		Assert.True(runner.IsFinished);

		runner.Resume();
		await secondFinish.Task.WaitAsync(TimeSpan.FromSeconds(3));
		await runner.StopAsync();

		Assert.Equal(2, finishCount);
		Assert.True(frames.Count >= 4);
		Assert.Equal(start, frames.ElementAt(2));
	}

	[Fact]
	public async Task PausedPlaybackCanSeekAndRemainPaused()
	{
		var start = DateTime.UtcNow;
		var target = start.AddSeconds(15);
		var runner = new ReplayFileRunner([
			new KyoshinMonitorImageReplayData { Time = start },
			new KyoshinMonitorImageReplayData { Time = start.AddSeconds(30) },
		]) { SpeedMultiplier = 0.1f };
		var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var seekComplete = new TaskCompletionSource<DateTime>(TaskCreationOptions.RunContinuationsAsynchronously);
		runner.DataArrived += (_, _) => firstFrame.TrySetResult();
		runner.Seeked += time => seekComplete.TrySetResult(time);

		runner.Start();
		await firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(2));
		runner.Pause();
		runner.Seek(target);

		Assert.Equal(target, await seekComplete.Task.WaitAsync(TimeSpan.FromSeconds(2)));
		Assert.True(runner.IsPaused);
		Assert.Equal(target, runner.CurrentTime);
		await runner.StopAsync();
	}

	[Fact]
	public async Task SeekingBetweenFramesPublishesTheMostRecentFrameAtTheSeekTime()
	{
		var start = DateTime.UtcNow;
		var first = new KyoshinMonitorImageReplayData { Time = start };
		var second = new KyoshinMonitorImageReplayData { Time = start.AddSeconds(20) };
		var target = start.AddSeconds(10);
		var runner = new ReplayFileRunner([first, second]) { SpeedMultiplier = 0.1f };
		var seekFrame = new TaskCompletionSource<(DateTime Time, ReplayData[] Data)>(TaskCreationOptions.RunContinuationsAsynchronously);
		runner.DataArrived += (time, data) =>
		{
			if (time == target)
				seekFrame.TrySetResult((time, data));
		};

		runner.Start();
		runner.Pause();
		runner.Seek(target);

		var result = await seekFrame.Task.WaitAsync(TimeSpan.FromSeconds(2));
		Assert.Equal(target, result.Time);
		Assert.Same(first, Assert.Single(result.Data));
		Assert.True(runner.IsPaused);
		await runner.StopAsync();
	}

	[Fact]
	public async Task SeekingOutsideTheReplayRangeClampsToTheNearestEnd()
	{
		var start = DateTime.UtcNow;
		var end = start.AddSeconds(10);
		var runner = new ReplayFileRunner([
			new KyoshinMonitorImageReplayData { Time = start },
			new KyoshinMonitorImageReplayData { Time = end },
		]) { SpeedMultiplier = 0.1f };
		var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var seekComplete = new TaskCompletionSource<DateTime>(TaskCreationOptions.RunContinuationsAsynchronously);
		runner.DataArrived += (_, _) => firstFrame.TrySetResult();
		runner.Seeked += time => seekComplete.TrySetResult(time);

		runner.Start();
		await firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(2));
		runner.Pause();
		runner.Seek(end.AddMinutes(1));

		Assert.Equal(end, await seekComplete.Task.WaitAsync(TimeSpan.FromSeconds(2)));
		Assert.Equal(end, runner.CurrentTime);
		await runner.StopAsync();
	}
}
