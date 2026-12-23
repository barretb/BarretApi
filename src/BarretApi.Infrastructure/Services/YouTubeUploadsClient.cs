using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Web;
using BarretApi.Core.Configuration;
using BarretApi.Core.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BarretApi.Infrastructure.Services;

public sealed partial class YouTubeUploadsClient(
	HttpClient httpClient,
	IOptions<YouTubeOptions> options,
	IMemoryCache cache,
	ILogger<YouTubeUploadsClient> logger)
{
	internal const string ApiKeyHeader = "X-Goog-Api-Key";
	private const string ApiRoot = "https://youtube.googleapis.com/youtube/v3/";
	private readonly HttpClient _httpClient = httpClient;
	private readonly string? _apiKey = options.Value.ApiKey?.Trim();
	private readonly IMemoryCache _cache = cache;
	private readonly ILogger<YouTubeUploadsClient> _logger = logger;

	[GeneratedRegex(@"\AUC[A-Za-z0-9_-]{22}\z")]
	private static partial Regex ChannelIdPattern();

	// Null delegates to RSS. A successful response with no public uploads is a valid feed.
	internal async Task<IReadOnlyList<BlogFeedEntry>?> TryReadAsync(Uri feed, CancellationToken ct)
	{
		if (string.IsNullOrWhiteSpace(_apiKey) || GetChannelId(feed) is not { } channelId)
		{
			return null;
		}

		// Bound the entire lookup, including the shared HTTP resilience policy.
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
		timeout.CancelAfter(TimeSpan.FromSeconds(10));
		try
		{
			var entries = await ReadUploadsAsync(channelId, timeout.Token);
			_logger.LogInformation("Read {Count} public uploads from YouTube Data API for {ChannelId}", entries.Count, channelId);
			return entries;
		}
		catch (Exception ex) when (!ct.IsCancellationRequested)
		{
			// Never include headers, response bodies or credential validation messages in logs.
			_logger.LogWarning("YouTube Data API unavailable for {ChannelId} ({Reason}, HTTP {Status}). Falling back to RSS",
				channelId, ex.GetType().Name, (int?)(ex as HttpRequestException)?.StatusCode);
			return null;
		}
	}

	private static string? GetChannelId(Uri feed)
	{
		if (feed.Scheme != Uri.UriSchemeHttps || !feed.IsDefaultPort || feed.UserInfo.Length != 0
			|| feed.Host is not ("www.youtube.com" or "youtube.com") || feed.AbsolutePath != "/feeds/videos.xml")
		{
			return null;
		}

		var query = HttpUtility.ParseQueryString(feed.Query);
		var id = query["channel_id"];
		return query["playlist_id"] is null && id is not null && ChannelIdPattern().IsMatch(id) ? id : null;
	}

	private async Task<IReadOnlyList<BlogFeedEntry>> ReadUploadsAsync(string channelId, CancellationToken ct)
	{
		var cacheKey = ("youtube-uploads", channelId);
		var playlistId = await _cache.GetOrCreateAsync(cacheKey, async entry =>
		{
			entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(1);
			var channels = await GetAsync<Channel>($"channels?part=contentDetails&id={channelId}", ct);
			var id = channels.FirstOrDefault()?.ContentDetails?.RelatedPlaylists?.Uploads;
			return !string.IsNullOrWhiteSpace(id) ? id : throw new InvalidDataException("Missing uploads playlist.");
		});

		try
		{
			var items = await GetAsync<PlaylistItem>(
				$"playlistItems?part=snippet,contentDetails,status&maxResults=50&playlistId={Uri.EscapeDataString(playlistId!)}", ct);
			return items.Where(IsPublic).Select(ToEntry).DistinctBy(e => e.EntryIdentity).ToList();
		}
		catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
		{
			_cache.Remove(cacheKey);
			throw;
		}
	}

	private async Task<IReadOnlyList<T>> GetAsync<T>(string path, CancellationToken ct) where T : class
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, ApiRoot + path);
		request.Headers.Add(ApiKeyHeader, _apiKey);
		using var response = await _httpClient.SendAsync(request, ct);
		response.EnsureSuccessStatusCode();
		var result = await response.Content.ReadFromJsonAsync<ItemList<T>>(ct);
		if (result?.Items is null || result.Items.Any(item => item is null))
		{
			throw new InvalidDataException("Invalid YouTube list response.");
		}
		return result.Items;
	}

	private static bool IsPublic(PlaylistItem item)
	{
		return item.Status?.PrivacyStatus switch
		{
			"public" => true,
			"private" or "unlisted" => false,
			_ => throw new InvalidDataException("Missing video visibility.")
		};
	}

	private static BlogFeedEntry ToEntry(PlaylistItem item)
	{
		var videoId = item.ContentDetails?.VideoId;
		var snippet = item.Snippet;
		if (string.IsNullOrWhiteSpace(videoId) || string.IsNullOrWhiteSpace(snippet?.Title)
			|| item.ContentDetails?.VideoPublishedAt is not { } published)
		{
			throw new InvalidDataException("Incomplete YouTube video metadata.");
		}

		// Use the Atom ID across both sources. Playlist item IDs identify a different resource.
		var identity = $"yt:video:{videoId}";
		return new BlogFeedEntry
		{
			EntryIdentity = identity,
			Guid = identity,
			CanonicalUrl = $"https://www.youtube.com/watch?v={Uri.EscapeDataString(videoId)}",
			Title = snippet.Title,
			PublishedAtUtc = published.ToUniversalTime(),
			Summary = snippet.Description?.Trim(),
			HeroImageUrl = snippet.Thumbnails?.High?.Url ?? snippet.Thumbnails?.Medium?.Url ?? snippet.Thumbnails?.Default?.Url,
			Authors = string.IsNullOrWhiteSpace(snippet.VideoOwnerChannelTitle) ? [] : [snippet.VideoOwnerChannelTitle.Trim()],
			Tags = RssBlogFeedReader.ExtractInlineHashtags(snippet.Description)
		};
	}

	private sealed record ItemList<T>(List<T>? Items);
	private sealed record Channel(ChannelDetails? ContentDetails);
	private sealed record ChannelDetails(Playlists? RelatedPlaylists);
	private sealed record Playlists(string? Uploads);
	private sealed record PlaylistItem(VideoDetails? ContentDetails, Snippet? Snippet, Visibility? Status);
	private sealed record VideoDetails(string? VideoId, DateTimeOffset? VideoPublishedAt);
	private sealed record Visibility(string? PrivacyStatus);
	private sealed record Snippet(string? Title, string? Description, Thumbnails? Thumbnails, string? VideoOwnerChannelTitle);
	private sealed record Thumbnails(Thumbnail? High, Thumbnail? Medium, Thumbnail? Default);
	private sealed record Thumbnail(string? Url);
}
