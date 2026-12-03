using KyoshinEewViewer.Core.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Core.Services;

public sealed record GitHubReleaseDownloadSource(Uri Uri, string Name);

public static class GitHubReleaseDownloadSourceResolver
{
	private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(20);
	private static readonly (string Prefix, string Name)[] GitHubMirrors = [
		("https://ghproxy.net/", "ghproxy.net"),
		("https://ghfast.top/", "ghfast.top"),
		("https://gh-proxy.com/", "gh-proxy.com"),
	];

	public static IReadOnlyList<GitHubReleaseDownloadSource> GetCandidates(GitHubReleaseAsset asset)
	{
		var sources = new List<GitHubReleaseDownloadSource>();
		var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		void Add(Uri uri, string name)
		{
			if (seenUrls.Add(uri.AbsoluteUri))
				sources.Add(new(uri, name));
		}

		if (TryResolveAssetApiUrl(asset) is { } apiUri)
			Add(apiUri, "GitHub API");

		var browserUri = TryResolveBrowserDownloadUrl(asset);
		if (browserUri != null)
			Add(browserUri, "GitHub");

		// Mirrors may only be used when GitHub supplied a digest for the exact asset.
		// The caller verifies that digest before the APK is handed to Android.
		if (!string.IsNullOrWhiteSpace(asset.GetSha256Hash()) && browserUri != null)
		{
			foreach (var (prefix, name) in GitHubMirrors)
			{
				if (Uri.TryCreate(prefix + browserUri.AbsoluteUri, UriKind.Absolute, out var mirrorUri))
					Add(mirrorUri, name);
			}
		}

		if (sources.Count == 0)
			throw new InvalidDataException("The GitHub release asset download URL is missing or invalid.");
		return sources;
	}

	public static async Task<IReadOnlyList<GitHubReleaseDownloadSource>> ResolveAsync(
		HttpClient client,
		GitHubReleaseAsset asset,
		CancellationToken cancellationToken = default)
	{
		if (asset.Size <= 0)
			throw new InvalidDataException("The GitHub release asset size is missing.");

		var sources = GetCandidates(asset);
		var probeEnd = Math.Min(1023, asset.Size - 1);
		var probes = sources.Select(async (source, index) =>
		{
			using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			linkedCancellation.CancelAfter(ProbeTimeout);
			try
			{
				using var response = await SendRangeRequestAsync(
					client,
					source,
					0,
					probeEnd,
					asset.Size,
					linkedCancellation.Token)
					.ConfigureAwait(false);
				var probeBytes = await response.Content
					.ReadAsByteArrayAsync(linkedCancellation.Token)
					.ConfigureAwait(false);
				if (probeBytes.Length != probeEnd + 1)
					throw new ProbeRejectedException(
						$"The download source {source.Name} returned {probeBytes.Length} bytes " +
						$"for a {probeEnd + 1}-byte range probe.");
				return new ProbeResult(index, source, ProbeState.Ready);
			}
			catch (ProbeRejectedException)
			{
				return new ProbeResult(index, source, ProbeState.Rejected);
			}
			catch (HttpRequestException ex)
				when (ex.StatusCode is HttpStatusCode statusCode &&
					(int)statusCode is >= 400 and < 500)
			{
				return new ProbeResult(index, source, ProbeState.Rejected);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception)
			{
				// Connection problems must not permanently discard a source.
				return new ProbeResult(index, source, ProbeState.TransientFailure);
			}
		}).ToArray();

		var probeResults = await Task.WhenAll(probes).ConfigureAwait(false);
		var workingSources = probeResults
			.Where(result => result.State != ProbeState.Rejected)
			.OrderBy(result => result.State == ProbeState.Ready ? 0 : 1)
			.ThenBy(result => result.Index)
			.Select(result => result.Source)
			.ToList();

		if (workingSources.Count == 0)
			throw new HttpRequestException(
				$"No GitHub release download source passed the 1 KB range probe. " +
				$"Tried {string.Join(", ", sources.Select(source => source.Name))}.");
		return workingSources;
	}

	private static async Task<HttpResponseMessage> SendRangeRequestAsync(
		HttpClient client,
		GitHubReleaseDownloadSource source,
		long start,
		long end,
		long expectedSize,
		CancellationToken cancellationToken)
	{
		var request = new HttpRequestMessage(HttpMethod.Get, source.Uri);
		request.Headers.Accept.Add(new("application/octet-stream"));
		request.Headers.Accept.Add(new("*/*"));
		request.Headers.AcceptEncoding.Add(new("identity"));
		request.Headers.TryAddWithoutValidation("User-Agent", "KEVi-Android-Updater");
		request.Headers.Range = new RangeHeaderValue(start, end);
		var response = await client
			.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
			.ConfigureAwait(false);
		if (response.StatusCode != HttpStatusCode.PartialContent)
		{
			var statusCode = response.StatusCode;
			response.Dispose();
			throw new HttpRequestException(
				$"The download source {source.Name} returned HTTP {(int)statusCode}.",
				null,
				statusCode);
		}
		var contentRange = response.Content.Headers.ContentRange;
		if (contentRange?.From != start ||
			contentRange.To != end ||
			contentRange.Length != expectedSize)
		{
			var actualRange = contentRange?.ToString() ?? "<missing>";
			response.Dispose();
			throw new ProbeRejectedException(
				$"The download source {source.Name} returned an unexpected probe range " +
				$"{actualRange} for {expectedSize} bytes.");
		}
		if (response.Content.Headers.ContentEncoding.Count > 0)
		{
			var encodings = string.Join(", ", response.Content.Headers.ContentEncoding);
			response.Dispose();
			throw new ProbeRejectedException(
				$"The download source {source.Name} returned unsupported " +
				$"Content-Encoding {encodings}.");
		}
		return response;
	}

	private enum ProbeState
	{
		Ready,
		TransientFailure,
		Rejected,
	}

	private sealed record ProbeResult(
		int Index,
		GitHubReleaseDownloadSource Source,
		ProbeState State);

	private static Uri? TryResolveAssetApiUrl(GitHubReleaseAsset asset)
	{
		if (Uri.TryCreate(asset.Url, UriKind.Absolute, out var uri) &&
			string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
			string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase) &&
			uri.AbsolutePath.StartsWith("/repos/", StringComparison.Ordinal))
		{
			return uri;
		}

		var browserUri = TryResolveBrowserDownloadUrl(asset);
		if (browserUri != null && asset.Id > 0)
			return new($"https://api.github.com/repos/{GetRepositoryPath(browserUri)}/releases/assets/{asset.Id}");
		return null;
	}

	private static Uri? TryResolveBrowserDownloadUrl(GitHubReleaseAsset asset)
	{
		if (Uri.TryCreate(asset.BrowserDownloadUrl, UriKind.Absolute, out var uri) &&
			string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
			string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
			uri.AbsolutePath.Contains("/releases/download/", StringComparison.Ordinal))
		{
			return uri;
		}
		return null;
	}

	private static string GetRepositoryPath(Uri uri)
	{
		var segments = uri.AbsolutePath
			.Trim('/')
			.Split('/', StringSplitOptions.RemoveEmptyEntries);
		var releaseIndex = Array.FindIndex(
			segments,
			segment => string.Equals(segment, "releases", StringComparison.OrdinalIgnoreCase));
		if (releaseIndex < 2)
			throw new InvalidDataException("The GitHub release asset URL is invalid.");
		return string.Join('/', segments.Take(releaseIndex));
	}

	private sealed class ProbeRejectedException(string message) : IOException(message);
}
