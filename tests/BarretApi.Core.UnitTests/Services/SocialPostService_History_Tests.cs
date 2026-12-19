using System.Text.Json;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using BarretApi.Core.Services.Jobs;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;

namespace BarretApi.Core.UnitTests.Services;

public sealed class SocialPostService_History_Tests
{
	private readonly IPostHistoryRepository _repository = Substitute.For<IPostHistoryRepository>();
	private readonly IImageDownloadService _downloads = Substitute.For<IImageDownloadService>();
	private readonly List<PostHistoryDetails> _history = [];
	private readonly ISocialPlatformClient _client = Client("bluesky");
	private readonly ISocialPlatformClient _second = Client("mastodon");
	private readonly SocialPostService _service;

	public SocialPostService_History_Tests()
	{
		_repository.AddAsync(Arg.Do<PostHistoryDetails>(_history.Add), Arg.Any<CancellationToken>())
			.Returns(Task.CompletedTask);
		_service = new SocialPostService([_client, _second], new TextShorteningService(), new TextSplitterService(),
			_downloads, Substitute.For<IImageResizer>(), new HashtagService(), NullLogger<SocialPostService>.Instance,
			Substitute.For<IScheduledSocialPostRepository>(), history: new PostHistoryWriter(_repository, NullLogger<PostHistoryWriter>.Instance));
	}

	[Fact]
	public async Task PreservesReceiptsWithoutProviderSecrets_GivenMixedResults()
	{
		_second.PostAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<UploadedImage>>(), Arg.Any<CancellationToken>())
			.Returns(new PlatformPostResult
			{
				Platform = "mastodon",
				Success = false,
				ErrorCode = "AUTH_FAILED",
				ErrorMessage = "private credentials",
				Error = new Exception("secret")
			});

		await _service.PostAsync(new SocialPost { Text = "original", Hashtags = ["dotnet"] });

		var post = _history.ShouldHaveSingleItem();
		post.Kind.ShouldBe("Immediate");
		post.Status.ShouldBe("Partial");
		post.Text.ShouldBe("original");
		post.Results.Count.ShouldBe(2);
		var published = post.Results.Single(r => r.Success);
		published.PostId.ShouldBe("id");
		published.PostUrl.ShouldBe("https://example.com/id");
		published.PublishedText.ShouldNotBeNull().ShouldContain("#dotnet");
		post.Results.Single(r => !r.Success).ErrorCode.ShouldBe("AUTH_FAILED");
		JsonSerializer.Serialize(post).ShouldNotContain("private credentials");
	}

	[Fact]
	public async Task RecordsPreparationFailures_GivenImageDownloadError()
	{
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("private url"));

		await _service.PostAsync(new SocialPost { Text = "image", ImageUrls = [new ImageUrl { Url = "private url", AltText = "image" }] });

		var post = _history.ShouldHaveSingleItem();
		post.Status.ShouldBe("Failed");
		post.ImageCount.ShouldBe(1);
		post.Results.Count.ShouldBe(2);
		post.Results.ShouldAllBe(r => r.ErrorCode == "IMAGE_DOWNLOAD_FAILED");
		JsonSerializer.Serialize(post).ShouldNotContain("private url");
	}

	[Fact]
	public async Task IncludesMissingTargets_GivenUnconfiguredPlatform()
	{
		await _service.PostAsync(new SocialPost { Text = "hello", TargetPlatforms = ["Bluesky", "linkedin"] });

		var post = _history.ShouldHaveSingleItem();
		post.Status.ShouldBe("Partial");
		post.Results.Count.ShouldBe(2);
		post.Results.Single(r => r.Platform == "linkedin").ErrorCode.ShouldBe("PLATFORM_NOT_CONFIGURED");
	}

	[Fact]
	public async Task OmitsDrafts_GivenPreviewAndScheduling()
	{
		var post = new SocialPost { Text = "future", ScheduledForUtc = DateTimeOffset.UtcNow.AddHours(1) };

		await _service.PreviewAsync(post);
		await _service.ScheduleAsync(post);

		_history.ShouldBeEmpty();
	}

	[Fact]
	public async Task PreservesPartialThreadReceipts_GivenSegmentFailure()
	{
		_client.PostThreadAsync(Arg.Any<IReadOnlyList<ThreadSegmentPost>>(), Arg.Any<CancellationToken>())
			.Returns([new PlatformPostResult { Platform = "bluesky", Success = true, PostId = "root" },
				new PlatformPostResult { Platform = "bluesky", Success = false, ErrorCode = "RATE_LIMITED" }]);

		await _service.PostAsync(new SocialPost { Text = new string('x', 400), AutoThread = true, TargetPlatforms = ["bluesky"] });
		await _service.PostThreadAsync(new SocialThread
		{
			TargetPlatforms = ["bluesky"],
			Segments = [new ThreadPost { Text = "first" }, new ThreadPost { Text = "second" }]
		});

		_history.Count.ShouldBe(2);
		foreach (var post in _history)
		{
			post.Status.ShouldBe("Partial");
			var segments = post.Results.Single().Segments.ShouldNotBeNull();
			segments[0].PostId.ShouldBe("root");
			segments[1].ErrorCode.ShouldBe("RATE_LIMITED");
		}
	}

	[Fact]
	public async Task ReturnsSuccessWithoutReposting_GivenUnavailableHistoryStorage()
	{
		_repository.AddAsync(Arg.Any<PostHistoryDetails>(), Arg.Any<CancellationToken>()).ThrowsAsync(new IOException());

		var results = await _service.PostAsync(new SocialPost { Text = "once", TargetPlatforms = ["bluesky"] });

		results.Single().Success.ShouldBeTrue();
		await _client.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task LinksGeneratedPostsToTheRun_GivenAutomatedTip()
	{
		var jobs = Substitute.For<IScheduledJobRepository>();
		var job = new ScheduledJobRecord
		{
			Name = "daily",
			DisplayName = "Daily tip",
			JobType = "tip-of-day",
			CronExpression = "0 12 * * *",
			ArgumentsJson = """{"category":"dotnet"}""",
			IsEnabled = true,
			NextRunUtc = DateTimeOffset.UtcNow
		};
		jobs.GetDueAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns([job]);
		jobs.TryClaimAsync(job, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(true);
		var tips = Substitute.For<ITipOfDayRepository>();
		tips.GetEligibleByCategoryAsync("dotnet", Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
			.Returns([new TipOfDayRecord { TipId = "1", Category = "dotnet", Tip = "Use async" }]);
		var service = new TipOfDayService(tips, _service, Options.Create(new TipOfDayOptions()), NullLogger<TipOfDayService>.Instance);
		var handler = new TipOfDayJobHandler(service, NullLogger<TipOfDayJobHandler>.Instance);
		var dispatcher = new JobDispatcher(jobs, Substitute.For<IJobRunRepository>(), new JobHandlerRegistry([handler]),
			Options.Create(new JobSchedulerOptions()), TimeProvider.System, NullLogger<JobDispatcher>.Instance);

		await dispatcher.RunDueJobsAsync();
		await _service.PostAsync(new SocialPost { Text = "unrelated" });

		_history.Count.ShouldBe(2);
		_history[0].Kind.ShouldBe("Automated");
		_history[0].Source.ShouldBe("tip-of-day");
		var context = _history[0].Job.ShouldNotBeNull();
		context.Name.ShouldBe("daily");
		context.Trigger.ShouldBe("Scheduled");
		context.RunId.ShouldNotBeNullOrEmpty();
		context.Attempt.ShouldBe(1);
		_history[1].Job.ShouldBeNull();
	}

	private static ISocialPlatformClient Client(string name)
	{
		var client = Substitute.For<ISocialPlatformClient>();
		client.PlatformName.Returns(name);
		client.GetConfigurationAsync(Arg.Any<CancellationToken>()).Returns(new PlatformConfiguration { Name = name, MaxCharacters = 300 });
		client.PostAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<UploadedImage>>(), Arg.Any<CancellationToken>())
			.Returns(new PlatformPostResult { Platform = name, Success = true, PostId = "id", PostUrl = "https://example.com/id" });
		return client;
	}
}
