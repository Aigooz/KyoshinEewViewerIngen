using System;
using System.Threading;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Services.Audio;

/// <summary>
/// Host-provided low-level audio implementation.
/// </summary>
public interface IAudioBackend : IDisposable
{
	bool IsAvailable { get; }
	IAudioPlayback? Create(string path);
}

/// <summary>
/// One prepared audio stream. The owning sound service controls priority and reuse.
/// </summary>
public interface IAudioPlayback : IDisposable
{
	bool IsActive { get; }
	bool Play(double volume);
	bool Restart(double volume);
	void SetVolume(double volume);
	void Stop();
	Task<bool> WaitForEndAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Audio backend used by tests, the browser build, and unsupported hosts.
/// </summary>
public sealed class NullAudioBackend : IAudioBackend
{
	public static NullAudioBackend Instance { get; } = new();

	public bool IsAvailable => false;

	public IAudioPlayback? Create(string path) => null;

	public void Dispose()
	{
	}
}
