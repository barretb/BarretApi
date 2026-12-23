using System.Net;
using System.Net.Http.Json;
using BarretApi.Api.Auth;
using BarretApi.Api.Features.SocialPost;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using BarretApi.Infrastructure.Services;
using Microsoft.Extensions.Time.Testing;
using FastEndpoints;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;

namespace BarretApi.Api.UnitTests.Features.SocialPost;

[Collection<FastEndpointsCollection>]
public sealed partial class SocialCardEndpoint_HandleAsync_Tests : IAsyncDisposable
{
	private const string Route = "/api/social-posts";
	private const string Feed = "https://example.org/feed";
	private readonly ISocialPlatformClient _platform = Substitute.For<ISocialPlatformClient>();
	private readonly IImageDownloadService _downloads = Substitute.For<IImageDownloadService>();
	private readonly IBlogFeedReader _feed = Substitute.For<IBlogFeedReader>();
	private readonly IGitHubReleaseReader _releases = Substitute.For<IGitHubReleaseReader>();
	private readonly IGitHubReleaseClaims _claims = Substitute.For<IGitHubReleaseClaims>();
	private readonly IPostHistoryRepository _history = Substitute.For<IPostHistoryRepository>();
	private readonly IScheduledSocialPostRepository _scheduled = Substitute.For<IScheduledSocialPostRepository>();
	private readonly IScheduledPostImageStore _store = Substitute.For<IScheduledPostImageStore>();
	private readonly List<PostHistoryDetails> _records = [];
	private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
	private readonly WebApplication _app;
	private readonly HttpClient _client;

	public SocialCardEndpoint_HandleAsync_Tests()
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		_platform.PlatformName.Returns("bluesky");
		_platform.GetConfigurationAsync(Arg.Any<CancellationToken>()).Returns(new PlatformConfiguration
		{
			Name = "bluesky",
			MaxCharacters = 300,
			MaxImagePixels = 400_000
		});
		_platform.UploadImageAsync(Arg.Any<ImageData>(), Arg.Any<CancellationToken>())
			.Returns(new UploadedImage { PlatformImageId = "id", AltText = "test" });
		_platform.PostAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<UploadedImage>>(), Arg.Any<CancellationToken>())
			.Returns(new PlatformPostResult { Platform = "bluesky", Success = true });
		_history.AddAsync(Arg.Do<PostHistoryDetails>(_records.Add), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
		_history.ListAsync(Arg.Any<PostHistoryQuery>(), Arg.Any<CancellationToken>())
			.Returns(call => new PostHistoryPage(_records.Where(p => p.Source == call.Arg<PostHistoryQuery>().Source).ToList(), null));
		builder.Services.AddSingleton(_platform);
		builder.Services.AddSingleton(_downloads);
		builder.Services.AddSingleton(_feed);
		builder.Services.AddSingleton(_releases);
		builder.Services.AddSingleton(_claims);
		builder.Services.AddSingleton<GitHubReleaseService>();
		builder.Services.AddSingleton(_history);
		builder.Services.AddSingleton(_scheduled);
		builder.Services.AddSingleton(_store);
		builder.Services.AddSingleton<TimeProvider>(_clock);
		builder.Services.AddSingleton<ArchiveCooldown>();
		builder.Services.AddSingleton<RssRandomPostService>();
		builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new BlogPromotionOptions { FeedUrl = Feed }));
		builder.Services.AddSingleton<OnThisDayService>();
		builder.Services.AddSingleton<PostHistoryWriter>();
		builder.Services.AddSingleton<ISocialCardGenerator, SkiaSocialCardGenerator>();
		builder.Services.AddSingleton<IImageResizer, SkiaImageResizer>();
		builder.Services.AddSingleton<ITextShorteningService, TextShorteningService>();
		builder.Services.AddSingleton<ITextSplitterService, TextSplitterService>();
		builder.Services.AddSingleton<IHashtagService, HashtagService>();
		builder.Services.AddSingleton<SocialPostService>();
		builder.Configuration["Auth:ApiKey"] = "test-key";
		builder.Services.Configure<ApiKeyOptions>(builder.Configuration.GetSection(ApiKeyOptions.SectionName));
		builder.Services.AddAuthentication(ApiKeyAuthHandler.SchemeName)
			.AddScheme<AuthenticationSchemeOptions, ApiKeyAuthHandler>(ApiKeyAuthHandler.SchemeName, null);
		builder.Services.AddAuthorization();
		builder.Services.AddFastEndpoints(options =>
		{
			options.Assemblies = [typeof(SocialCardEndpoint).Assembly];
			options.Filter = type => type == typeof(SocialCardEndpoint)
				|| type == typeof(CreateSocialPostEndpoint) || type == typeof(CreateSocialPostUploadEndpoint)
				|| type == typeof(RssRandomPostEndpoint) || type == typeof(GitHubReleaseEndpoint) || type == typeof(OnThisDayEndpoint)
				|| type.Name.EndsWith("Validator", StringComparison.Ordinal);
		});
		_app = builder.Build();
		_app.UseAuthentication();
		_app.UseAuthorization();
		_app.UseFastEndpoints();
		_app.StartAsync().GetAwaiter().GetResult();
		_client = _app.GetTestClient();
		_client.DefaultRequestHeaders.Add(ApiKeyAuthHandler.HeaderName, "test-key");
	}

	[Theory]
	[InlineData("social")]
	[InlineData("quote")]
	public async Task RendersJpegWithoutPublishing_GivenValidCard(string kind)
	{
		using var response = await _client.PostAsJsonAsync(Route + "/cards",
			new { kind, text = new string('A', 320), attribution = new string('B', 72) });

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		response.Content.Headers.ContentType?.MediaType.ShouldBe("image/jpeg");
		var bytes = await response.Content.ReadAsByteArrayAsync();
		new SkiaImageResizer().GetDimensions(bytes).ShouldBe((1200, 630));
		AssertNoPublication();
	}

	[Fact]
	public async Task RequiresAuthentication_GivenCardRequest()
	{
		_client.DefaultRequestHeaders.Clear();

		using var response = await _client.PostAsJsonAsync(Route + "/cards", new { text = "Hello" });

		response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
	}

	[Fact]
	public async Task RejectsInvalidInputs_GivenCardOrArchiveRequest()
	{
		var images = new[] { new { url = "https://example.org/image", altText = "Image" } };
		foreach (var (path, body) in new (string, object)[]
		{
			("/cards", new { text = " " }),
			("/cards", new { text = "Hello", attribution = "two\nlines" }),
			("", new { card = new { kind = "other", text = "Hello" } }),
			("", new { card = new { text = "Hello" }, images }),
			("", new { text = new string('a', 321), card = new { kind = "social" } }),
			("/rss-random", new { feedUrl = Feed, cooldownDays = -1 })
		})
		{
			using var response = await _client.PostAsJsonAsync(Route + path, body);
			response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		}
		AssertNoPublication();
	}

	[Fact]
	public async Task PreviewsPreparedCard_GivenFutureScheduleAndDryRun()
	{
		using var response = await _client.PostAsJsonAsync(Route, new
		{
			dryRun = true,
			scheduledFor = DateTimeOffset.UtcNow.AddDays(1),
			card = new { kind = "quote", text = "A sample quote", attribution = "Example" }
		});

		var result = await ReadPreviewAsync(response);
		result.ShortenedText.ShouldBe("A sample quote — Example");
		var image = result.ImagePreviews.ShouldNotBeNull().Single();
		image.AltText.ShouldBe(result.ShortenedText);
		image.ConvertedOrResized.ShouldBeTrue();
		(image.Width * image.Height).ShouldBeLessThanOrEqualTo(400_000);
		image.PreparedBytes.ShouldBeInRange(1, (int)image.MaxBytes);
		var (width, height) = new SkiaImageResizer().GetDimensions(image.ThumbnailJpeg);
		(width * height).ShouldBeLessThanOrEqualTo(230_400);
	}

	[Fact]
	public async Task StoresGeneratedBytes_GivenScheduledSocialCardUsingCaption()
	{
		_store.UploadAsync(Arg.Any<string>(), 0, Arg.Any<byte[]>(), "image/jpeg", Arg.Any<CancellationToken>())
			.Returns("private/card");

		using var response = await _client.PostAsJsonAsync(Route, new
		{
			text = "A scheduled post",
			card = new { kind = "social" },
			scheduledFor = DateTimeOffset.UtcNow.AddDays(1)
		});

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		await _scheduled.Received().SaveScheduledAsync(Arg.Is<ScheduledSocialPostRecord>(record =>
			record != null && record.UploadedImages.Single().BlobName == "private/card"
			&& record.UploadedImages.Single().AltText == "A scheduled post"), Arg.Any<CancellationToken>());
		await _platform.DidNotReceiveWithAnyArgs().PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task PreviewsUploadedImage_GivenMultipartDryRun()
	{
		using var form = new MultipartFormDataContent();
		var jpeg = new SkiaSocialCardGenerator().Generate(new SocialCardCommand("Hello"));
		var file = new ByteArrayContent(jpeg.Content);
		file.Headers.ContentType = new("image/jpeg");
		form.Add(file, "images", "test.jpg");
		form.Add(new StringContent("Test image"), "altTexts");
		form.Add(new StringContent("Hello"), "text");
		form.Add(new StringContent("true"), "dryRun");

		using var response = await _client.PostAsync(Route + "/upload", form);

		var result = await ReadPreviewAsync(response);
		result.ImagePreviews.ShouldNotBeNull().Single().AltText.ShouldBe("Test image");
	}

	[Theory]
	[InlineData(true, "IMAGE_DOWNLOAD_FAILED")]
	[InlineData(false, "IMAGE_PREPARATION_FAILED")]
	public async Task ReportsMediaFailure_GivenUnavailableOrCorruptImage(bool missing, string error)
	{
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(new ImageData { Content = [1, 2], AltText = "Image", ContentType = "image/jpeg" }));
		if (missing)
		{
			_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>())
				.Returns(Task.FromException<ImageData>(new HttpRequestException()));
		}

		using var response = await _client.PostAsJsonAsync(Route, new
		{
			dryRun = true,
			text = "Caption",
			images = new[] { new { url = "https://example.org/image", altText = "Image" } }
		});

		var result = await ReadPreviewAsync(response);
		result.Success.ShouldBeFalse();
		result.ShortenedText.ShouldBe("Caption");
		result.ErrorCode.ShouldBe(error);
	}

	[Theory]
	[InlineData(null, "Archive title — example.org")]
	[InlineData("https://example.org/image.jpg", "Hero")]
	public async Task PrefersHeroAndFallsBackToCard_GivenArchiveDryRun(string? hero, string expected)
	{
		SetFeed("post", hero);
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>())
			.Returns(new SkiaSocialCardGenerator().Generate(new SocialCardCommand("Hero")));

		using var response = await _client.PostAsJsonAsync(Route + "/rss-random", new { feedUrl = Feed, dryRun = true });

		var result = await ReadPreviewAsync(response);
		result.ImagePreviews.ShouldNotBeNull().Single().AltText.ShouldBe(expected);
		_downloads.ReceivedCalls().Count().ShouldBe(hero is null ? 0 : 1);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task PreviewsArchiveCardWithoutPublishing_GivenMissingOrUnreadableHero(bool missing)
	{
		SetFeed("article", "https://example.org/broken.jpg");
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>()).Returns(missing
			? Task.FromException<ImageData>(new HttpRequestException("Not found"))
			: Task.FromResult(new ImageData { Content = [1, 2], AltText = "Invalid", ContentType = "image/jpeg" }));

		using var response = await _client.PostAsJsonAsync(Route + "/rss-random", new { feedUrl = Feed, dryRun = true });

		var result = await ReadPreviewAsync(response);
		result.Success.ShouldBeTrue();
		result.ImagePreviews.ShouldNotBeNull().Single().AltText.ShouldBe("Archive title — example.org");
		_downloads.ReceivedCalls().Count().ShouldBe(1);
	}

	[Fact]
	public async Task HonorsPreviousPagesAndPartialSuccess_GivenLegacyArchiveHistory()
	{
		SetFeed("article");
		var failed = new PostDeliveryDetails { Platform = "bluesky", Success = false };
		var record = new PostHistoryDetails
		{
			Id = "old",
			AttemptedAtUtc = _clock.GetUtcNow().AddDays(-179),
			CompletedAtUtc = _clock.GetUtcNow(),
			Source = "rss-random",
			Kind = "Automated",
			Text = "Title\nhttps://example.org/article/#old",
			Hashtags = [],
			Status = "Failed",
			Results = [failed]
		};
		_records.Add(record);
		using var eligible = await _client.PostAsJsonAsync(Route + "/rss-random", new { feedUrl = Feed, dryRun = true });
		eligible.StatusCode.ShouldBe(HttpStatusCode.OK);
		var partial = record with { Results = [failed, new PostDeliveryDetails { Platform = "mastodon", Success = true }] };
		_history.ListAsync(Arg.Is<PostHistoryQuery>(q => q != null && q.Source == "rss-random"
			&& q.From == _clock.GetUtcNow().AddDays(-180)), Arg.Any<CancellationToken>())
			.Returns(call => call.Arg<PostHistoryQuery>().ContinuationToken == "more"
				? new PostHistoryPage([partial], null) : new PostHistoryPage([record], "more"));

		using var excluded = await _client.PostAsJsonAsync(Route + "/rss-random", new { feedUrl = Feed, dryRun = true });

		excluded.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
		_records.Count.ShouldBe(1);
	}

	[Fact]
	public async Task ExcludesSameEntryUntilExpiry_GivenChangedUrlAndPersistedHistory()
	{
		SetFeed("original");
		using var published = await _client.PostAsJsonAsync(Route + "/rss-random", new { feedUrl = Feed });
		published.StatusCode.ShouldBe(HttpStatusCode.OK);
		var original = _records.Single();
		original.ArchiveEntryIdentity.ShouldNotBeNullOrWhiteSpace();
		SetFeed("renamed");

		using var excluded = await _client.PostAsJsonAsync(Route + "/rss-random", new { feedUrl = Feed });
		excluded.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
		using var disabled = await _client.PostAsJsonAsync(Route + "/rss-random", new { feedUrl = Feed, cooldownDays = 0, dryRun = true });
		disabled.StatusCode.ShouldBe(HttpStatusCode.OK);
		_clock.SetUtcNow(original.AttemptedAtUtc.AddDays(180));
		using var expired = await _client.PostAsJsonAsync(Route + "/rss-random", new { feedUrl = Feed, dryRun = true });
		expired.StatusCode.ShouldBe(HttpStatusCode.OK);
		_records.Count.ShouldBe(1);
	}

	private const string ReleaseRoute = Route + "/github-release";
	private const string Repo = "example/project";

	private void SetReleases()
	{
		var current = new GitHubRelease(42, "v2", "New version",
			"## What's changed\n* [Fix login](https://example.org) by @user in https://example.org/pull/1\n- Support **Linux**\n- Third item",
			"https://github.com/example/project/releases/tag/v2", _clock.GetUtcNow(), false);
		_releases.GetPublishedAsync(Repo, Arg.Any<CancellationToken>()).Returns([
			current with { Id = 43, Tag = "v3-beta", Prerelease = true, PublishedAtUtc = current.PublishedAtUtc.AddHours(1) },
			current with { Id = 41, Tag = "v1", PublishedAtUtc = current.PublishedAtUtc.AddDays(-1) }, current
		]);
	}

	[Fact]
	public async Task PreviewsNewestStableReleaseAndCard_GivenOnlyRepository()
	{
		SetReleases();

		using var response = await _client.PostAsJsonAsync(ReleaseRoute, new { repository = Repo });

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var preview = (await response.Content.ReadFromJsonAsync<GitHubReleaseResponse>()).ShouldNotBeNull();
		preview.DryRun.ShouldBeTrue();
		preview.ReleaseId.ShouldBe(42);
		preview.Text.ShouldNotBeNull();
		preview.Text.ShouldContain("Fix login · Support Linux");
		preview.Text.ShouldNotContain("@user");
		preview.Text.ShouldNotContain("Third item");
		preview.Text.ShouldEndWith(preview.Url!);
		preview.Results.Single().ImagePreviews!.Single().AltText.ShouldContain("New version");
		_claims.ReceivedCalls().ShouldBeEmpty();
		AssertNoPublication();
	}

	[Fact]
	public async Task AvoidsRepeatingVersionOnCard_GivenReleaseTitleWithVersion()
	{
		_releases.GetPublishedAsync(Repo, Arg.Any<CancellationToken>()).Returns([
			new GitHubRelease(12, "v17.0.2", "Project 17.0.2", "<!--\ninternal comment\n-->\n## Release\nAdded support",
				"https://github.com/example/project/releases/tag/v17.0.2", _clock.GetUtcNow(), false)
		]);

		using var response = await _client.PostAsJsonAsync(ReleaseRoute, new { repository = Repo });

		var preview = (await response.Content.ReadFromJsonAsync<GitHubReleaseResponse>()).ShouldNotBeNull();
		preview.Results.Single().ImagePreviews!.Single().AltText.ShouldBe("Project 17.0.2 — example/project");
		preview.Text!.ShouldNotContain("internal comment");
		AssertNoPublication();
	}

	[Fact]
	public async Task SupportsCustomTextWithoutImages_GivenPrereleasePreview()
	{
		SetReleases();

		using var response = await _client.PostAsJsonAsync(ReleaseRoute, new
		{
			repository = Repo, includePrereleases = true, includeCard = false, template = "{type} {tag} for {repository} {url}"
		});

		var result = (await response.Content.ReadFromJsonAsync<GitHubReleaseResponse>()).ShouldNotBeNull();
		result.ReleaseId.ShouldBe(43);
		result.Text.ShouldStartWith("GitHub prerelease v3-beta for example/project");
		(result.Results.Single().ImagePreviews ?? []).ShouldBeEmpty();
		AssertNoPublication();
	}

	[Fact]
	public async Task PublishesOnlySelectedIdOnce_GivenRepeatedSubmission()
	{
		SetReleases();
		_claims.TryClaimAsync(Repo, 41, Arg.Any<CancellationToken>()).Returns(true, false);
		var request = new { repository = Repo, releaseId = 41, dryRun = false, platforms = new[] { "bluesky" } };

		using var first = await _client.PostAsJsonAsync(ReleaseRoute, request);
		using var repeat = await _client.PostAsJsonAsync(ReleaseRoute, request);

		first.StatusCode.ShouldBe(HttpStatusCode.OK);
		repeat.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		var record = _records.ShouldHaveSingleItem();
		record.Source.ShouldBe("github-release");
		record.Text.ShouldContain("v1");
		record.ImageCount.ShouldBe(1);
		await _platform.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
	}

	[Theory]
	[InlineData("""{"repository":"example/project","dryRun":false}""")]
	[InlineData("""{"repository":"example/.."}""")]
	[InlineData("""{"repository":"https://example.org"}""")]
	[InlineData("""{"repository":"example/project","platforms":["unknown"]}""")]
	[InlineData("""{"repository":"example/project","template":"{oops} {url}"}""")]
	[InlineData("""{"repository":"example/project","template":"Missing link"}""")]
	public async Task RejectsInvalidReleaseRequestBeforeFetching_GivenBadInput(string body)
	{
		using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

		using var response = await _client.PostAsync(ReleaseRoute, content);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		_releases.ReceivedCalls().ShouldBeEmpty();
		_claims.ReceivedCalls().ShouldBeEmpty();
		AssertNoPublication();
	}

	[Theory]
	[InlineData(43)]
	[InlineData(999)]
	public async Task AvoidsSubstitutingAnotherRelease_GivenExcludedOrMissingId(int id)
	{
		SetReleases();

		using var response = await _client.PostAsJsonAsync(ReleaseRoute, new { repository = Repo, releaseId = id, dryRun = false });

		response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		_claims.ReceivedCalls().ShouldBeEmpty();
		AssertNoPublication();
	}

	[Fact]
	public async Task RequiresApiKey_GivenReleasePreview()
	{
		_client.DefaultRequestHeaders.Remove(ApiKeyAuthHandler.HeaderName);

		using var response = await _client.PostAsJsonAsync(ReleaseRoute, new { repository = Repo });

		response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		_releases.ReceivedCalls().ShouldBeEmpty();
	}

	private void SetFeed(string path, string? hero = null)
	{
		_feed.ReadEntriesAsync(Feed, Arg.Any<CancellationToken>()).Returns([new BlogFeedEntry
		{
			Title = "Archive title", EntryIdentity = "guid", CanonicalUrl = $"https://example.org/{path}",
			HeroImageUrl = hero, PublishedAtUtc = _clock.GetUtcNow()
		}]);
	}

	private async Task<PlatformResult> ReadPreviewAsync(HttpResponseMessage response)
	{
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var preview = (await response.Content.ReadFromJsonAsync<CreateSocialPostResponse>()).ShouldNotBeNull();
		preview.DryRun.ShouldBeTrue();
		preview.PostedAt.ShouldBeNull();
		preview.Scheduled.ShouldBeFalse();
		AssertNoPublication();
		return preview.Results.Single();
	}

	private void AssertNoPublication()
	{
		_records.ShouldBeEmpty();
		_store.ReceivedCalls().ShouldBeEmpty();
		_scheduled.ReceivedCalls().ShouldBeEmpty();
		_platform.DidNotReceiveWithAnyArgs().UploadImageAsync(default!, default);
		_platform.DidNotReceiveWithAnyArgs().PostAsync(default!, default!, default);
	}

	public async ValueTask DisposeAsync()
	{
		_client.Dispose();
		await _app.DisposeAsync();
	}
}
