using KyoshinEewViewer.Services.Audio;
using ManagedBass;
using Microsoft.Extensions.Logging;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Desktop.Services;

public sealed class BassAudioBackend(ILogger<BassAudioBackend> logger) : IAudioBackend
{
	private bool _initialized;
	private bool _disposed;

	public bool IsAvailable
	{
		get
		{
			if (_disposed)
				return false;
			if (_initialized)
				return true;

			try
			{
				_initialized = Bass.Init();
				if (!_initialized)
					logger.LogWarning("Bass の初期化に失敗しました。 LastError:{LastError}", Bass.LastError);
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "Bass の初期化に失敗しました");
				_initialized = false;
			}
			return _initialized;
		}
	}

	public IAudioPlayback? Create(string path)
	{
		if (!IsAvailable)
			return null;

		try
		{
			var channel = Bass.CreateStream(path);
			if (channel == 0)
			{
				logger.LogWarning("音声ストリームの作成に失敗しました。 LastError:{LastError} Path:{Path}", Bass.LastError, path);
				return null;
			}
			return new BassAudioPlayback(channel);
		}
		catch (Exception ex)
		{
			logger.LogWarning(ex, "音声ストリームの作成中に例外が発生しました。 Path:{Path}", path);
			return null;
		}
	}

	public void Dispose()
	{
		if (_disposed)
			return;
		_disposed = true;

		if (_initialized)
		{
			try
			{
				Bass.Free();
			}
			catch
			{
				// Process shutdown is best effort.
			}
			_initialized = false;
		}
		GC.SuppressFinalize(this);
	}

	private sealed class BassAudioPlayback : IAudioPlayback
	{
		private int _channel;
		private readonly TaskCompletionSource<bool> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private bool _disposed;

		public BassAudioPlayback(int channel)
		{
			_channel = channel;
			Bass.ChannelSetSync(channel, SyncFlags.Onetime | SyncFlags.End, 0,
				(_, _, _, _) => _ended.TrySetResult(true));
		}

		public bool IsActive
		{
			get
			{
				if (_channel == 0)
					return false;
				try
				{
					return Bass.ChannelIsActive(_channel) != PlaybackState.Stopped;
				}
				catch
				{
					return false;
				}
			}
		}

		public bool Play(double volume)
		{
			if (_channel == 0)
				return false;
			try
			{
				SetVolume(volume);
				return Bass.ChannelPlay(_channel);
			}
			catch
			{
				return false;
			}
		}

		public bool Restart(double volume)
		{
			if (_channel == 0)
				return false;
			try
			{
				SetVolume(volume);
				var reset = Bass.ChannelSetPosition(_channel, 0);
				if (Bass.ChannelIsActive(_channel) == PlaybackState.Playing)
					return reset;
				return reset && Bass.ChannelPlay(_channel);
			}
			catch
			{
				return false;
			}
		}

		public void SetVolume(double volume)
		{
			if (_channel == 0)
				return;
			Bass.ChannelSetAttribute(_channel, ChannelAttribute.Volume, Math.Clamp(volume, 0, 1));
		}

		public void Stop()
		{
			if (_channel == 0)
				return;
			try
			{
				Bass.ChannelStop(_channel);
			}
			catch
			{
				// The channel may already have been freed by completion handling.
			}
		}

		public Task<bool> WaitForEndAsync(CancellationToken cancellationToken = default)
			=> _ended.Task.WaitAsync(cancellationToken);

		public void Dispose()
		{
			if (_disposed)
				return;
			_disposed = true;

			var channel = Interlocked.Exchange(ref _channel, 0);
			if (channel != 0)
			{
				try
				{
					Bass.StreamFree(channel);
				}
				catch
				{
					// Native shutdown is best effort.
				}
			}
			_ended.TrySetResult(false);
		}
	}
}
