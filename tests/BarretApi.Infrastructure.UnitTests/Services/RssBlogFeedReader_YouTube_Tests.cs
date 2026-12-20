using System.Net;
using System.Text;
using BarretApi.Core.Configuration;
using BarretApi.Infrastructure.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;

namespace BarretApi.Infrastructure.UnitTests.Services;

public sealed class RssBlogFeedReader_YouTube_Tests : IDisposable
{
	private const string Channel = "UCaciQifLSjfFijQUHrfA6yg";
	private const string Feed = "https://www.youtube.com/feeds/videos.xml?channel_id=" + Channel;
	private const string Key = "test-only-key";
	private const string Channels = """
		{"items":[{"contentDetails":{"relatedPlaylists":{"uploads":"UUtest"}}}]}
		""";
	private const string Uploads = """
		{"items":[
		  {"id":"playlist-item-id","status":{"privacyStatus":"public"},
		   "snippet":{"title":"API title","description":"An example #dotnet #Aspire #DotNet",
		     "publishedAt":"2020-04-15T00:00:00Z",
		     "thumbnails":{"high":{"url":"https://i.ytimg.com/vi/Abc123-xy_Z/hqdefault.jpg"},
		       "default":{"url":"https://i.ytimg.com/small.jpg"}}},
		   "contentDetails":{"videoId":"Abc123-xy_Z","videoPublishedAt":"2026-04-15T11:30:00-04:00"}},
		  {"status":{"privacyStatus":"private"}},
		  {"status":{"privacyStatus":"unlisted"}},
		  {"status":{"privacyStatus":"public"},"snippet":{"title":"Duplicate"},
		   "contentDetails":{"videoId":"Abc123-xy_Z","videoPublishedAt":"2026-04-15T15:30:00Z"}}
		]}
		""";
	private const string Atom = """
		<feed xmlns="http://www.w3.org/2005/Atom">
		  <id>yt:channel:UCaciQifLSjfFijQUHrfA6yg</id><title>Channel</title>
		  <entry>
		    <id>yt:video:Abc123-xy_Z</id><title>RSS title</title>
		    <link rel="alternate" href="https://www.youtube.com/watch?v=Abc123-xy_Z" />
		    <published>2026-04-15T15:30:00Z</published>
		  </entry>
		</feed>
		""";

	private readonly MemoryCache _cache = new(new MemoryCacheOptions());
	private readonly StubHandler _api = new();
	private readonly StubHandler _rss = new();
	private readonly HttpClient _google;
	private readonly HttpClient _feeds;

	public RssBlogFeedReader_YouTube_Tests()
	{
		_google = new HttpClient(_api);
		_feeds = new HttpClient(_rss);
		_api.Response = uri => Json(uri.AbsolutePath.EndsWith("/channels", StringComparison.Ordinal) ? Channels : Uploads);
		_rss.Response = _ => new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = new StringContent(Atom, Encoding.UTF8, "application/atom+xml")
		};
	}

	[Fact]
	public async Task MapsPublicUploadsAndCachesOnlyPlaylistId_GivenChannelFeed()
	{
		var entry = (await Reader().ReadEntriesAsync()).Single();
		await Reader().ReadEntriesAsync(Feed);

		_rss.Requests.ShouldBeEmpty();
		_api.Requests.Count.ShouldBe(3);
		_api.Requests[0].Url.AbsolutePath.ShouldBe("/youtube/v3/channels");
		_api.Requests[0].Url.Query.ShouldContain("id=" + Channel);
		_api.Requests[1].Url.AbsolutePath.ShouldBe("/youtube/v3/playlistItems");
		_api.Requests[1].Url.Query.ShouldContain("playlistId=UUtest");
		_api.Requests[1].Url.Query.ShouldContain("part=snippet,contentDetails,status");
		_api.Requests[2].Url.ShouldBe(_api.Requests[1].Url);
		foreach (var request in _api.Requests)
		{
			request.Url.GetLeftPart(UriPartial.Authority).ShouldBe("https://youtube.googleapis.com");
			request.Url.ToString().ShouldNotContain(Key);
			request.Key.ShouldBe(Key);
		}
		entry.EntryIdentity.ShouldBe("yt:video:Abc123-xy_Z");
		entry.Guid.ShouldBe(entry.EntryIdentity);
		entry.Title.ShouldBe("API title");
		entry.CanonicalUrl.ShouldBe("https://www.youtube.com/watch?v=Abc123-xy_Z");
		entry.Summary.ShouldBe("An example #dotnet #Aspire #DotNet");
		entry.Tags.ShouldBe(["dotnet", "Aspire"]);
		entry.HeroImageUrl.ShouldBe("https://i.ytimg.com/vi/Abc123-xy_Z/hqdefault.jpg");
		entry.PublishedAtUtc.ShouldBe(new DateTimeOffset(2026, 4, 15, 15, 30, 0, TimeSpan.Zero));
	}

	[Theory]
	[InlineData(null, Feed)]
	[InlineData("   ", Feed)]
	[InlineData(Key, "https://example.org/feeds/videos.xml?channel_id=" + Channel)]
	[InlineData(Key, "https://www.youtube.com.example.org/feeds/videos.xml?channel_id=" + Channel)]
	[InlineData(Key, "https://www.youtube.com/feeds/videos.xml?playlist_id=PLtest")]
	[InlineData(Key, "https://www.youtube.com/feeds/videos.xml?channel_id=invalid")]
	[InlineData(Key, "https://www.youtube.com/other?channel_id=" + Channel)]
	public async Task ReadsRssDirectly_GivenMissingKeyOrUnrelatedFeed(string? key, string feed)
	{
		var entry = (await Reader(key).ReadEntriesAsync(feed)).Single();

		entry.Title.ShouldBe("RSS title");
		_api.Requests.ShouldBeEmpty();
		_rss.Requests.Single().Url.ShouldBe(new Uri(feed));
		_rss.Requests.Single().Key.ShouldBeNull();
	}

	[Theory]
	[InlineData(403)]
	[InlineData(429)]
	[InlineData(503)]
	public async Task PreservesIdentityWithoutForwardingKey_GivenApiFailureAfterSuccess(int status)
	{
		var reader = Reader();
		var api = (await reader.ReadEntriesAsync(Feed)).Single();
		_api.Response = _ => new HttpResponseMessage((HttpStatusCode)status);

		var rss = (await reader.ReadEntriesAsync(Feed)).Single();

		rss.Title.ShouldBe("RSS title");
		rss.EntryIdentity.ShouldBe(api.EntryIdentity);
		rss.CanonicalUrl.ShouldBe(api.CanonicalUrl);
		_rss.Requests.Single().Url.ShouldBe(new Uri(Feed));
		_rss.Requests.Single().Key.ShouldBeNull();
	}

	[Theory]
	[InlineData("not json")]
	[InlineData("{}")]
	[InlineData("{\"items\":[]}")]
	[InlineData("{\"items\":[{}]}")]
	public async Task FallsBackWithoutCachingFailure_GivenInvalidChannelResponse(string response)
	{
		_api.Response = _ => Json(response);
		await Reader().ReadEntriesAsync(Feed);
		await Reader().ReadEntriesAsync(Feed);

		_rss.Requests.Count.ShouldBe(2);
		_api.Requests.Count.ShouldBe(2);
	}

	[Fact]
	public async Task LooksUpPlaylistIdsSeparately_GivenTwoChannels()
	{
		var other = Feed.Replace(Channel, "UC" + new string('a', 22));
		var reader = Reader();

		await reader.ReadEntriesAsync(Feed);
		await reader.ReadEntriesAsync(other);
		await reader.ReadEntriesAsync(Feed);

		_api.Requests.Count.ShouldBe(5);
		_api.Requests[2].Url.Query.ShouldContain("id=UC" + new string('a', 22));
		_rss.Requests.ShouldBeEmpty();
	}

	[Fact]
	public async Task UsesRssPublicationDate_GivenMissingVideoPublishedAt()
	{
		_api.Response = uri => Json(uri.AbsolutePath.EndsWith("/channels", StringComparison.Ordinal)
			? Channels : Uploads.Replace("videoPublishedAt", "missing"));

		var entry = (await Reader().ReadEntriesAsync()).Single();

		entry.Title.ShouldBe("RSS title");
		entry.PublishedAtUtc.ShouldBe(new DateTimeOffset(2026, 4, 15, 15, 30, 0, TimeSpan.Zero));
		_rss.Requests.Count.ShouldBe(1);
	}

	[Fact]
	public async Task RefreshesPlaylistIdOnNextPoll_GivenMissingPlaylist()
	{
		_api.Response = uri => uri.AbsolutePath.EndsWith("/channels", StringComparison.Ordinal)
			? Json(Channels) : new HttpResponseMessage(HttpStatusCode.NotFound);

		await Reader().ReadEntriesAsync();
		await Reader().ReadEntriesAsync();

		_api.Requests.Count.ShouldBe(4);
		_rss.Requests.Count.ShouldBe(2);
	}

	[Fact]
	public async Task ReturnsEmptyWithoutRss_GivenEmptyPublicPlaylist()
	{
		_api.Response = uri => Json(uri.AbsolutePath.EndsWith("/channels", StringComparison.Ordinal) ? Channels : """{"items":[]}""");

		(await Reader().ReadEntriesAsync()).ShouldBeEmpty();

		_rss.Requests.ShouldBeEmpty();
	}

	[Fact]
	public async Task ReportsFailureToScheduler_GivenBothSourcesUnavailable()
	{
		_api.Response = _ => throw new TaskCanceledException("API timeout");
		_rss.Response = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

		var error = await Should.ThrowAsync<HttpRequestException>(() => Reader().ReadEntriesAsync());

		error.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
		_rss.Requests.Single().Key.ShouldBeNull();
	}

	[Fact]
	public async Task SkipsFallback_GivenCallerCancellation()
	{
		using var cancellation = new CancellationTokenSource();
		_api.Response = _ =>
		{
			cancellation.Cancel();
			throw new OperationCanceledException(cancellation.Token);
		};

		await Should.ThrowAsync<OperationCanceledException>(() => Reader().ReadEntriesAsync(cancellation.Token));

		_rss.Requests.ShouldBeEmpty();
	}

	private RssBlogFeedReader Reader(string? key = Key)
	{
		var client = new YouTubeUploadsClient(_google, Options.Create(new YouTubeOptions { ApiKey = key }),
			_cache, NullLogger<YouTubeUploadsClient>.Instance);
		return new RssBlogFeedReader(_feeds, Options.Create(new BlogPromotionOptions { FeedUrl = Feed }),
			NullLogger<RssBlogFeedReader>.Instance, client);
	}

	private static HttpResponseMessage Json(string body)
	{
		return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
	}

	private sealed class StubHandler : HttpMessageHandler
	{
		public List<(Uri Url, string? Key)> Requests { get; } = [];
		public Func<Uri, HttpResponseMessage> Response { get; set; } = _ => throw new InvalidOperationException();

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var url = request.RequestUri!;
			Requests.Add((url, request.Headers.TryGetValues("X-Goog-Api-Key", out var values) ? values.Single() : null));
			return Task.FromResult(Response(url));
		}
	}

	public void Dispose()
	{
		_google.Dispose();
		_feeds.Dispose();
		_cache.Dispose();
	}
}
