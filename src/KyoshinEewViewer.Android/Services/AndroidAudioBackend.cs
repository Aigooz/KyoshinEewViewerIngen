using Android.App;
using Android.Media;
using KyoshinEewViewer.Services.Audio;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Android.Services;

public sealed class AndroidAudioBackend : IAudioBackend
{
	public bool IsAvailable => true;

	public IAudioPlayback? Create(string path)
	{
		try
		{
			// MediaPlayer consumes app-private files; SAF content URIs are copied by
			// the file picker path before a sound reaches this backend.
			var source = path;
			if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.Scheme == "content")
			{
				var context = MainActivity.Current ?? Application.Context;
				var input = context.ContentResolver?.OpenInputStream(global::Android.Net.Uri.Parse(path));
				if (input is null)
					return null;
				var directory = Path.Combine(global::Android.App.Application.Context.CacheDir?.AbsolutePath
					?? throw new InvalidOperationException("Cache directory is unavailable"), "audio");
				Directory.CreateDirectory(directory);
				source = Path.Combine(directory, $"{Guid.NewGuid():N}.audio");
				using var output = File.Create(source);
				input.CopyTo(output);
				input.Dispose();
			}

			var player = new AudioPlayback(source);
			return player;
		}
		catch (Exception)
		{
			return null;
		}
	}

	public void Dispose()
	{
	}

	private sealed class AudioPlayback : IAudioPlayback
	{
		private readonly MediaPlayer _player = new();
		private readonly TaskCompletionSource<bool> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private bool _disposed;
		private double _volume;

		public AudioPlayback(string path)
		{
			if (!File.Exists(path))
				throw new FileNotFoundException("Audio file was not found.", path);

			var attributesBuilder = new AudioAttributes.Builder()
				.SetUsage(AudioUsageKind.Notification)
				.SetContentType(AudioContentType.Sonification);
			var attributes = attributesBuilder?.Build();
			if (attributes == null)
				throw new InvalidOperationException("Audio attributes could not be created.");
			_player.SetAudioAttributes(attributes);
			_player.SetOnCompletionListener(new CompletionListener(() => End(true)));
			_player.SetOnErrorListener(new ErrorListener(() => End(false)));
			_player.SetDataSource(path);
			_player.Prepare();
		}

		public bool IsActive
		{
			get
			{
				if (_disposed)
					return false;
				try
				{
					return _player.IsPlaying;
				}
				catch
				{
					return false;
				}
			}
		}

		public bool Play(double volume)
		{
			if (_disposed)
				return false;
			try
			{
				SetVolume(volume);
				_player.Start();
				return _player.IsPlaying;
			}
			catch
			{
				return false;
			}
		}

		public bool Restart(double volume)
		{
			if (_disposed)
				return false;
			try
			{
				SetVolume(volume);
				_player.SeekTo(0);
				if (!_player.IsPlaying)
					_player.Start();
				return true;
			}
			catch
			{
				return false;
			}
		}

		public void SetVolume(double volume)
		{
			if (_disposed)
				return;
			_volume = Math.Clamp(volume, 0, 1);
			_player.SetVolume((float)_volume, (float)_volume);
		}

		public void Stop()
		{
			if (_disposed)
				return;
			try
			{
				_player.Stop();
			}
			catch
			{
				// The player can already be stopped by Android.
			}
			End(false);
		}

		public Task<bool> WaitForEndAsync(CancellationToken cancellationToken = default)
			=> _ended.Task.WaitAsync(cancellationToken);

		public void Dispose()
		{
			if (_disposed)
				return;
			_disposed = true;
			try
			{
				_player.Reset();
				_player.Release();
			}
			catch
			{
				// Native MediaPlayer may already be released during shutdown.
			}
			_ended.TrySetResult(false);
		}

		private void End(bool succeeded)
			=> _ended.TrySetResult(succeeded);

		private sealed class CompletionListener(Action onCompletion) : Java.Lang.Object, MediaPlayer.IOnCompletionListener
		{
			public void OnCompletion(MediaPlayer? mp) => onCompletion();
		}

		private sealed class ErrorListener(Action onError) : Java.Lang.Object, MediaPlayer.IOnErrorListener
		{
			public bool OnError(MediaPlayer? mp, MediaError what, int extra)
			{
				onError();
				return true;
			}
		}
	}
}
