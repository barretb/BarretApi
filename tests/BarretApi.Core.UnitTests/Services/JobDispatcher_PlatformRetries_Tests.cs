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

public sealed class JobDispatcher_PlatformRetries_Tests
{
	private readonly IScheduledJobRepository _jobs = Substitute.For<IScheduledJobRepository>();
	private readonly IJobRunRepository _runs = Substitute.For<IJobRunRepository>();
	private readonly ITipOfDayRepository _tips = Substitute.For<ITipOfDayRepository>();
	private readonly IBlogPostPromotionRepository _promotions = Substitute.For<IBlogPostPromotionRepository>();
	private readonly IBlogFeedReader _feed = Substitute.For<IBlogFeedReader>();
	private readonly IImageDownloadService _downloads = Substitute.For<IImageDownloadService>();
	private readonly ISocialPlatformClient _blue = Client("bluesky");
	private readonly ISocialPlatformClient _mastodon = Client("mastodon");
	private readonly List<PostHistoryDetails> _history = [];
	private readonly SocialPostService _service;
	private readonly ScheduledJobRecord _job = new()
	{
		Name = "daily",
		DisplayName = "Daily",
		JobType = "tip-of-day",
		CronExpression = "0 12 * * *",
		ArgumentsJson = """{"category":"dotnet"}""",
		IsEnabled = true,
		NextRunUtc = DateTimeOffset.UtcNow.AddMinutes(-1),
		MaxRetryCount = 2,
		RetryBaseDelaySeconds = 0
	};

	public JobDispatcher_PlatformRetries_Tests()
	{
		_jobs.GetDueAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns([_job]);
		_jobs.GetByNameAsync(_job.Name, Arg.Any<CancellationToken>()).Returns(_job);
		_jobs.TryClaimAsync(_job, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(true);
		_tips.GetEligibleByCategoryAsync("dotnet", Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
			.Returns([new TipOfDayRecord { TipId = "1", Category = "dotnet", Tip = "Use async" }]);
		_promotions.TryReserveAsync(Arg.Any<BlogPostPromotionRecord>(), Arg.Any<CancellationToken>()).Returns(true);
		var repository = Substitute.For<IPostHistoryRepository>();
		repository.AddAsync(Arg.Do<PostHistoryDetails>(_history.Add), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
		var resizer = Substitute.For<IImageResizer>();
		resizer.ResizeToFit(Arg.Any<byte[]>(), Arg.Any<long>(), Arg.Any<long?>()).Returns(c => c.Arg<byte[]>());
		_service = new SocialPostService([_blue, _mastodon], new TextShorteningService(), new TextSplitterService(),
			_downloads, resizer, new HashtagService(), NullLogger<SocialPostService>.Instance,
			history: new PostHistoryWriter(repository, NullLogger<PostHistoryWriter>.Instance));
	}

	[Fact]
	public async Task RetriesOnlyRemainingPlatforms_GivenStaggeredRecovery()
	{
		SetResults(_blue, "RATE_LIMITED", null);
		SetResults(_mastodon, "RATE_LIMITED", "RATE_LIMITED", null);

		await Dispatcher().RunDueJobsAsync();

		_history.Select(h => h.Job!.Attempt).ShouldBe([1, 2, 3]);
		_history.Select(h => h.Results.Count).ShouldBe([2, 2, 1]);
		_history.Select(h => h.Job!.PublicationId).Distinct().Single().ShouldNotBeNullOrEmpty();
		_history.Select(h => h.Text).Distinct().Single().ShouldContain("Use async");
		_history.Last().Results.Single().Platform.ShouldBe("mastodon");
		_job.LastRunError.ShouldBeNull();
		_job.ConsecutiveFailureCount.ShouldBe(0);
		await _blue.ReceivedWithAnyArgs(2).PostAsync(default!, default!, default);
		await _mastodon.ReceivedWithAnyArgs(3).PostAsync(default!, default!, default);
		await _tips.ReceivedWithAnyArgs(1).GetEligibleByCategoryAsync(default!, default, default);
		await _tips.ReceivedWithAnyArgs(1).MarkPostedAsync(default!, default, default);
		await _runs.Received(1).AddAsync(Arg.Is<JobRunRecord>(r => r != null && r.AttemptCount == 3
			&& r.Status == JobRunStatus.Succeeded), Arg.Any<CancellationToken>());
	}

	[Theory]
	[InlineData(0)]
	[InlineData(2)]
	public async Task HonorsRetryBudgetAndPreservesPartialOutcome_GivenPersistentRateLimit(int retries)
	{
		_job.MaxRetryCount = retries;
		SetResults(_mastodon, "RATE_LIMITED");

		await Dispatcher().RunDueJobsAsync();

		_history.Count.ShouldBe(retries + 1);
		await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
		await _mastodon.ReceivedWithAnyArgs(retries + 1).PostAsync(default!, default!, default);
		_job.LastRunError.ShouldNotBeNull().ShouldContain("mastodon");
		_job.ConsecutiveFailureCount.ShouldBe(1);
	}

	[Theory]
	[InlineData("PLATFORM_ERROR")]
	[InlineData("UNKNOWN_ERROR")]
	[InlineData("AUTH_FAILED")]
	[InlineData("VALIDATION_FAILED")]
	public async Task DoesNotReplayHandler_GivenAmbiguousOrPermanentFailures(string code)
	{
		SetResults(_blue, code);
		SetResults(_mastodon, code);

		await Dispatcher().RunDueJobsAsync();

		_history.Single().Status.ShouldBe("Failed");
		_job.LastRunStatus.ShouldBe(JobRunStatus.Failed);
		await _tips.ReceivedWithAnyArgs(1).GetEligibleByCategoryAsync(default!, default, default);
		await _tips.DidNotReceiveWithAnyArgs().MarkPostedAsync(default!, default, default);
	}

	[Fact]
	public async Task DoesNotRepeatAPublish_GivenFailureSavingTheTip()
	{
		_tips.MarkPostedAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
			.ThrowsAsync(new IOException("storage unavailable"));

		await Dispatcher().RunDueJobsAsync();

		_history.Single().Status.ShouldBe("Succeeded");
		_job.LastRunStatus.ShouldBe(JobRunStatus.Failed);
		await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task RetriesManualJobWithoutMovingSchedule_GivenFailedPlatform()
	{
		var next = _job.NextRunUtc;
		SetResults(_mastodon, "RATE_LIMITED", null);

		await Dispatcher().RunManuallyAsync(_job.Name);

		_job.NextRunUtc.ShouldBe(next);
		_history.Count.ShouldBe(2);
		_history[1].Job!.Trigger.ShouldBe("Manual");
		_history[1].Results.Single().Platform.ShouldBe("mastodon");
	}

	[Fact]
	public async Task PreservesContentAndReceiptsPerEntry_GivenMultipleRssPosts()
	{
		var first = Entry("First");
		var second = Entry("Second");
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([first, second]);
		var image = new ImageData { Content = [1, 2, 3], ContentType = "image/jpeg", AltText = "test" };
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>()).Returns(image);
		SetResults(_mastodon, "RATE_LIMITED", null, null);

		await FeedDispatcher().RunDueJobsAsync();

		_history.Select(h => h.Job!.Attempt).ShouldBe([1, 2, 1]);
		_history[0].Job!.PublicationId.ShouldBe(_history[1].Job!.PublicationId);
		_history[2].Job!.PublicationId.ShouldNotBe(_history[0].Job!.PublicationId);
		_history[1].Results.Single().Platform.ShouldBe("mastodon");
		_history[1].Text.ShouldBe(_history[0].Text);
		_history[2].Text.ShouldNotBe(_history[0].Text);
		await _feed.ReceivedWithAnyArgs(1).ReadEntriesAsync(default!, default);
		await _downloads.ReceivedWithAnyArgs(2).DownloadAsync(default!, default);
		await _mastodon.Received(3).UploadImageAsync(image, Arg.Any<CancellationToken>());
		await _blue.ReceivedWithAnyArgs(2).PostAsync(default!, default!, default);
		await _mastodon.ReceivedWithAnyArgs(2).GetConfigurationAsync(default);
		_job.LastRunStatus.ShouldBe(JobRunStatus.Succeeded);
	}

	[Fact]
	public async Task BlocksNextPoll_GivenUncertainRssDeliveries()
	{
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([Entry("news")]);
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>()).Returns(
			new ImageData { Content = [1], ContentType = "image/jpeg", AltText = "test" });
		SetResults(_blue, "PLATFORM_ERROR");
		SetResults(_mastodon, "PLATFORM_ERROR");
		BlogPostPromotionRecord? saved = null;
		_promotions.UpsertAsync(Arg.Do<BlogPostPromotionRecord>(r => saved = r), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
		_promotions.GetByEntryIdentityAsync("news", Arg.Any<CancellationToken>()).Returns(_ => saved);
		var dispatcher = FeedDispatcher();

		await dispatcher.RunDueJobsAsync();
		await dispatcher.RunDueJobsAsync();

		saved.ShouldNotBeNull().InitialPostStatus.ShouldBe(PostAttemptStatus.NeedsReview);
		_history.Count.ShouldBe(1);
	}

	[Fact]
	public async Task ReportsUnconfiguredTargetOnce_GivenAnotherPlatformRecovers()
	{
		_job.ArgumentsJson = """{"category":"dotnet","platforms":["bluesky","Bluesky","mastodon","linkedin"]}""";
		SetResults(_mastodon, "RATE_LIMITED", null);

		await Dispatcher().RunDueJobsAsync();

		_history.First().Results.Single(r => r.Platform == "linkedin").ErrorCode.ShouldBe("PLATFORM_NOT_CONFIGURED");
		_history.Last().Results.Single().Platform.ShouldBe("mastodon");
		_job.LastRunError.ShouldNotBeNull().ShouldContain("linkedin");
		await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task StopsAtReservedOccurrence_GivenCancellationBeforeRetry()
	{
		using var cancellation = new CancellationTokenSource();
		var scheduled = _job.NextRunUtc;
		SetResults(_mastodon, "RATE_LIMITED");
		_mastodon.WhenForAnyArgs(client => client.PostAsync(default!, default!, default)).Do(_ => cancellation.Cancel());

		await Dispatcher().RunDueJobsAsync(cancellation.Token);

		_history.Single().Status.ShouldBe("Partial");
		_job.LastRunStatus.ShouldBe(JobRunStatus.Aborted);
		(_job.NextRunUtc > scheduled).ShouldBeTrue();
		await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
		await _mastodon.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task SkipsEntry_GivenAnotherWorkerReservedTheSamePost()
	{
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([Entry("news")]);
		_promotions.TryReserveAsync(Arg.Any<BlogPostPromotionRecord>(), Arg.Any<CancellationToken>()).Returns(false);

		await FeedDispatcher().RunDueJobsAsync();

		_history.ShouldBeEmpty();
		await _promotions.DidNotReceiveWithAnyArgs().UpsertAsync(default!, default);
	}

	[Fact]
	public async Task RetriesReminderOnlyOnFailedPlatform_GivenRateLimit()
	{
		var record = new BlogPostPromotionRecord
		{
			EntryIdentity = "old",
			FeedUrl = "https://example.org/feed",
			Title = "Previous",
			CanonicalUrl = "https://example.org/old",
			PublishedAtUtc = DateTimeOffset.UtcNow.AddDays(-3),
			InitialPostStatus = PostAttemptStatus.Succeeded,
			InitialPostSucceededAtUtc = DateTimeOffset.UtcNow.AddDays(-2)
		};
		_promotions.GetAllAsync(Arg.Any<CancellationToken>()).Returns([record]);
		SetResults(_blue, "RATE_LIMITED", null);

		await FeedDispatcher(reminders: true).RunDueJobsAsync();

		record.ReminderPostStatus.ShouldBe(PostAttemptStatus.Succeeded);
		_history.Select(h => h.Source).Distinct().Single().ShouldBe("rss-reminder");
		_history[1].Results.Single().Platform.ShouldBe("bluesky");
		await _mastodon.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
		await _promotions.ReceivedWithAnyArgs(1).TryReserveAsync(default!, default);
	}

	[Fact]
	public async Task DoesNotPost_GivenLostClaimBeforePublication()
	{
		_jobs.TryClaimAsync(_job, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(true, false);

		await Dispatcher().RunDueJobsAsync();

		_history.ShouldBeEmpty();
		await _jobs.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
		await _runs.Received(1).AddAsync(Arg.Is<JobRunRecord>(r => r != null && r.Status == JobRunStatus.Aborted), Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task DoesNotReplayPublishedSegments_GivenBrokenThread()
	{
		_blue.PostThreadAsync(Arg.Any<IReadOnlyList<ThreadSegmentPost>>(), Arg.Any<CancellationToken>())
			.Returns([new PlatformPostResult { Platform = "bluesky", Success = true, PostId = "first" },
				new PlatformPostResult { Platform = "bluesky", Success = false, ErrorCode = "RATE_LIMITED" }]);
		var handler = Substitute.For<IScheduledJobHandler>();
		handler.JobType.Returns(_job.JobType);
		handler.ExecuteAsync(Arg.Any<JobExecutionContext>(), Arg.Any<CancellationToken>()).Returns(async _ =>
		{
			await _service.PostAsync(new SocialPost { Text = new string('x', 400), AutoThread = true, TargetPlatforms = ["bluesky"] });
			return JobExecutionResult.Fail("broken thread");
		});

		await Dispatcher(handler).RunDueJobsAsync();

		_history.Single().Status.ShouldBe("Partial");
		await _blue.ReceivedWithAnyArgs(1).PostThreadAsync(default!, default);
	}

	[Fact]
	public async Task DoesNotRetry_GivenImmediateApiPost()
	{
		SetResults(_mastodon, "RATE_LIMITED", null);

		await _service.PostAsync(new SocialPost { Text = "immediate" });

		_history.Single().Kind.ShouldBe("Immediate");
		await _mastodon.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
	}

	private JobDispatcher Dispatcher(IScheduledJobHandler? handler = null)
	{
		var service = new TipOfDayService(_tips, _service, Options.Create(new TipOfDayOptions()), NullLogger<TipOfDayService>.Instance);
		handler ??= new TipOfDayJobHandler(service, NullLogger<TipOfDayJobHandler>.Instance);
		return new JobDispatcher(_jobs, _runs, new JobHandlerRegistry([handler]), Options.Create(new JobSchedulerOptions()),
			TimeProvider.System, NullLogger<JobDispatcher>.Instance);
	}

	private JobDispatcher FeedDispatcher(bool reminders = false)
	{
		_job.JobType = "rss-promotion";
		_job.ArgumentsJson = null;
		var options = Options.Create(new BlogPromotionOptions
		{
			FeedUrl = "https://example.org/feed",
			EnableReminderPosts = reminders,
			TableStorage = new BlogPromotionTableStorageOptions { ConnectionString = "UseDevelopmentStorage=true" }
		});
		var service = new BlogPromotionOrchestrator(_feed, _promotions, _service, options, NullLogger<BlogPromotionOrchestrator>.Instance);
		return Dispatcher(new RssPromotionJobHandler(service, NullLogger<RssPromotionJobHandler>.Instance));
	}

	private static BlogFeedEntry Entry(string id)
	{
		return new BlogFeedEntry
		{
			EntryIdentity = id,
			Title = id,
			CanonicalUrl = $"https://example.org/{id}",
			HeroImageUrl = $"https://example.org/{id}.jpg",
			PublishedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1)
		};
	}

	private static ISocialPlatformClient Client(string name)
	{
		var client = Substitute.For<ISocialPlatformClient>();
		client.PlatformName.Returns(name);
		client.GetConfigurationAsync(Arg.Any<CancellationToken>()).Returns(new PlatformConfiguration { Name = name, MaxCharacters = 300 });
		client.UploadImageAsync(Arg.Any<ImageData>(), Arg.Any<CancellationToken>())
			.Returns(new UploadedImage { PlatformImageId = "image", AltText = "test" });
		SetResults(client, (string?)null);
		return client;
	}

	private static void SetResults(ISocialPlatformClient client, params string?[] codes)
	{
		var name = client.PlatformName;
		var results = codes.Select(code => new PlatformPostResult
		{
			Platform = name,
			Success = code is null,
			ErrorCode = code,
			PostId = code is null ? "posted" : null
		}).ToArray();
		client.PostAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<UploadedImage>>(), Arg.Any<CancellationToken>())
			.Returns(results[0], results[1..]);
	}
}
