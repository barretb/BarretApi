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

public sealed partial class JobDispatcher_PlatformRetries_Tests
{
	private readonly IScheduledJobRepository _jobs = Substitute.For<IScheduledJobRepository>();
	private readonly IJobRunRepository _runs = Substitute.For<IJobRunRepository>();
	private readonly ITipOfDayRepository _tips = Substitute.For<ITipOfDayRepository>();
	private readonly IBlogPostPromotionRepository _promotions = Substitute.For<IBlogPostPromotionRepository>();
	private readonly IBlogFeedReader _feed = Substitute.For<IBlogFeedReader>();
	private readonly ISocialCardGenerator _cards = Substitute.For<ISocialCardGenerator>();
	private readonly IImageDownloadService _downloads = Substitute.For<IImageDownloadService>();
	private readonly ISocialPlatformClient _blue = Client("bluesky");
	private readonly ISocialPlatformClient _mastodon = Client("mastodon");
	private readonly List<PostHistoryDetails> _history = [];
	private readonly IPostHistoryRepository _repository = Substitute.For<IPostHistoryRepository>();
	private readonly IScheduledPostImageStore _store = Substitute.For<IScheduledPostImageStore>();
	private readonly IEmailNotificationService _email = Substitute.For<IEmailNotificationService>();
	private readonly List<string> _messages = [];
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
		_cards.Generate(Arg.Any<SocialCardCommand>()).Returns(new ImageData
		{
			Content = [1, 2],
			AltText = "Fallback",
			ContentType = "image/jpeg"
		});
		_jobs.GetDueAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns([_job]);
		_jobs.GetByNameAsync(_job.Name, Arg.Any<CancellationToken>()).Returns(_job);
		_jobs.TryClaimAsync(_job, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(true);
		_tips.GetEligibleByCategoryAsync("dotnet", Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
			.Returns([new TipOfDayRecord { TipId = "1", Category = "dotnet", Tip = "Use async" }]);
		_promotions.TryReserveAsync(Arg.Any<BlogPostPromotionRecord>(), Arg.Any<CancellationToken>()).Returns(true);
		_repository.AddAsync(Arg.Do<PostHistoryDetails>(_history.Add), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
		_store.UploadAsync(Arg.Any<string>(), 0, Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
			.Returns("private/snapshot");
		_email.SendPostFailureNotificationAsync(Arg.Any<string>(), Arg.Do<FailureEmailDetails>(details => _messages.Add(details.ToPlainText())),
			Arg.Any<IDictionary<string, string>>(), Arg.Any<CancellationToken>()).Returns(EmailDeliveryStatus.Accepted);
		var resizer = Substitute.For<IImageResizer>();
		resizer.ResizeToFit(Arg.Any<byte[]>(), Arg.Any<long>(), Arg.Any<long?>()).Returns(c => c.Arg<byte[]>());
		_service = new SocialPostService([_blue, _mastodon], new TextShorteningService(), new TextSplitterService(),
			_downloads, resizer, new HashtagService(), NullLogger<SocialPostService>.Instance,
			history: new PostHistoryWriter(_repository, NullLogger<PostHistoryWriter>.Instance, _store));
	}

	[Fact]
	public async Task RetriesOnlyRemainingPlatforms_GivenStaggeredRecovery()
	{
		SetResults(_blue, "RATE_LIMITED", null);
		SetResults(_mastodon, "RATE_LIMITED", "RATE_LIMITED", null);

		await Dispatcher().RunDueJobsAsync();

		_history.Select(h => h.Job!.Attempt).ShouldBe([1, 2, 3]);
		_messages.ShouldBeEmpty();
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
		var message = _messages.Single();
		message.ShouldContain($"Posting history ID: {_history.Last().Id}");
		message.ShouldContain($"GET /api/social-posts/history/{_history.Last().Id}");
		message.ShouldContain($"POST /api/social-posts/history/{_history.Last().Id}/retry");
		message.ShouldContain("""{"platforms":["mastodon"]}""");
		message.ShouldContain("RATE_LIMITED");
		message.ShouldContain("X-Api-Key");
		message.ShouldNotContain("bluesky");
		message.ShouldNotContain("private/snapshot");
		foreach (var earlier in _history.SkipLast(1))
		{
			message.ShouldNotContain(earlier.Id);
		}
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
		_messages.ShouldBeEmpty();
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
	public async Task ReusesOneCardAcrossPlatformsAndRetries_GivenBrokenRssHero()
	{
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([Entry("news")]);
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>()).ThrowsAsync(new HttpRequestException());
		SetResults(_mastodon, "RATE_LIMITED", null);

		await FeedDispatcher().RunDueJobsAsync();

		_cards.ReceivedCalls().Count().ShouldBe(1);
		await _downloads.ReceivedWithAnyArgs(1).DownloadAsync(default!, default);
		await _blue.Received(1).UploadImageAsync(Arg.Is<ImageData>(i => i != null && i.AltText == "Fallback"), Arg.Any<CancellationToken>());
		await _mastodon.Received(2).UploadImageAsync(Arg.Is<ImageData>(i => i != null && i.AltText == "Fallback"), Arg.Any<CancellationToken>());
		_history.Select(h => h.ImageCount).ShouldBe([1, 1]);
		_job.ConsecutiveFailureCount.ShouldBe(0);
		_messages.ShouldBeEmpty();
	}

	[Fact]
	public async Task KeepsImageFailure_GivenBrokenHeroAndUnavailableCardGenerator()
	{
		_job.MaxRetryCount = 0;
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([Entry("news")]);
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>()).ThrowsAsync(new HttpRequestException());
		_cards.Generate(Arg.Any<SocialCardCommand>()).Throws(new InvalidOperationException("render failed"));

		await FeedDispatcher().RunDueJobsAsync();

		_job.LastRunStatus.ShouldBe(JobRunStatus.Failed);
		_history.Single().Results.ShouldAllBe(r => r.ErrorCode == "IMAGE_DOWNLOAD_FAILED");
		await _blue.DidNotReceiveWithAnyArgs().PostAsync(default!, default!, default);
		await _mastodon.DidNotReceiveWithAnyArgs().PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task UsesFallbackOnlyForMissingHeroes_GivenMixedFeed()
	{
		var missing = new BlogFeedEntry
		{
			EntryIdentity = "missing",
			Title = "Title",
			CanonicalUrl = "https://example.org/missing",
			PublishedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-10)
		};
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([Entry("one"), missing]);
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>())
			.Returns(new ImageData { Content = [3], AltText = "Hero", ContentType = "image/jpeg" });

		await FeedDispatcher().RunDueJobsAsync();

		_cards.Received(1).Generate(new SocialCardCommand("Title", Attribution: "example.org", Label: "New post"));
		_cards.ReceivedCalls().Count().ShouldBe(1);
		await _blue.Received(1).UploadImageAsync(Arg.Is<ImageData>(i => i != null && i.AltText == "Fallback"), Arg.Any<CancellationToken>());
		await _blue.Received(1).UploadImageAsync(Arg.Is<ImageData>(i => i != null && i.AltText == "Hero"), Arg.Any<CancellationToken>());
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
		_cards.Received(1).Generate(new SocialCardCommand("Previous", Attribution: "example.org", Label: "In case you missed it"));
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
		var message = _messages.Single();
		message.ShouldContain(_history.Single().Id);
		message.ShouldContain("Do not replay");
		message.ShouldNotContain("/retry");
		message.ShouldNotContain("confirmNotPublished");
		await _blue.ReceivedWithAnyArgs(1).PostThreadAsync(default!, default);
	}

	[Fact]
	public async Task DoesNotRetry_GivenImmediateApiPost()
	{
		SetResults(_mastodon, "RATE_LIMITED", null);

		await _service.PostAsync(new SocialPost { Text = "immediate" });

		_history.Single().Kind.ShouldBe("Immediate");
		_messages.ShouldBeEmpty();
		await _mastodon.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task GroupsFinalFailuresByHistoryId_GivenDifferentLastAttempts()
	{
		SetResults(_blue, "AUTH_FAILED");
		SetResults(_mastodon, "RATE_LIMITED");

		await Dispatcher().RunDueJobsAsync();

		_job.LastRunStatus.ShouldBe(JobRunStatus.Failed);
		var message = _messages.Single();
		message.ShouldContain($"POST /api/social-posts/history/{_history[0].Id}/retry{Environment.NewLine}{{\"platforms\":[\"bluesky\"]}}");
		message.ShouldNotContain(_history[1].Id);
		message.ShouldContain($"POST /api/social-posts/history/{_history[2].Id}/retry{Environment.NewLine}{{\"platforms\":[\"mastodon\"]}}");
		message.ShouldContain("AUTH_FAILED");
		message.ShouldContain("RATE_LIMITED");
		await _email.Received(1).SendPostFailureNotificationAsync("job:daily", Arg.Is<FailureEmailDetails>(d => d.ToPlainText() == message),
			Arg.Is<IDictionary<string, string>>(c => c != null && c["RunId"] == _history[0].Job!.RunId && c["Attempts"] == "3"),
			Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task SeparatesConfirmationAndExcludesPrivateData_GivenUncertainDelivery()
	{
		_blue.PostAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<UploadedImage>>(), Arg.Any<CancellationToken>())
			.Returns(new PlatformPostResult
			{
				Platform = "bluesky",
				Success = false,
				ErrorCode = "PLATFORM_ERROR",
				ErrorMessage = "Bearer private-token",
				Error = new IOException("private-exception")
			});
		SetResults(_mastodon, "AUTH_FAILED");

		await Dispatcher().RunDueJobsAsync();

		var message = _messages.Single();
		message.ShouldContain("""{"platforms":["mastodon"]}""");
		message.ShouldContain("""{"platforms":["bluesky"],"confirmNotPublished":true}""");
		message.ShouldContain("verifying the post is absent");
		message.ShouldNotContain("private");
		message.ShouldNotContain("Use async");
	}

	[Fact]
	public async Task SendsOneSummary_GivenMultipleUnresolvedFeedEntries()
	{
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([Entry("one"), Entry("two")]);
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>())
			.Returns(new ImageData { Content = [1], ContentType = "image/jpeg", AltText = "test" });
		SetResults(_blue, "AUTH_FAILED", null);
		SetResults(_mastodon, null, "AUTH_FAILED");

		await FeedDispatcher().RunDueJobsAsync();

		var message = _messages.Single();
		_history.Count.ShouldBe(2);
		foreach (var post in _history)
		{
			message.ShouldContain(post.Id);
			message.ShouldContain(post.Job!.PublicationId!);
		}
		message.ShouldNotContain("example.org");
	}

	[Fact]
	public async Task IncludesFailedDelivery_GivenDirectPromotion()
	{
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([Entry("one")]);
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>())
			.Returns(new ImageData { Content = [1], ContentType = "image/jpeg", AltText = "test" });
		SetResults(_mastodon, "RATE_LIMITED");

		await PromotionService(false).RunAsync();

		AssertMastodonRetry();
	}

	[Fact]
	public async Task IncludesFailedDelivery_GivenDirectSatellitePost()
	{
		var client = Substitute.For<INasaGibsClient>();
		client.GetSnapshotAsync(Arg.Any<GibsSnapshotRequest>(), Arg.Any<CancellationToken>())
			.Returns(new GibsSnapshotEntry([1], new DateOnly(2026, 12, 19), NasaGibsOptions.Noaa21, 100, 100, "image/jpeg"));
		var satellite = new NasaGibsPostService(client, _service, Options.Create(new NasaGibsOptions()),
			NullLogger<NasaGibsPostService>.Instance, _email);
		SetResults(_mastodon, "RATE_LIMITED");

		await satellite.PostAsync(null, null, null, null, null, null, null, null, null, null, ["bluesky", "mastodon"]);

		AssertMastodonRetry();
	}

	[Fact]
	public async Task IncludesFailedDelivery_GivenScheduledPostWithHistory()
	{
		var queue = Substitute.For<IScheduledSocialPostRepository>();
		var record = new ScheduledSocialPostRecord
		{
			ScheduledPostId = "queued",
			ScheduledForUtc = DateTimeOffset.UtcNow,
			CreatedAtUtc = DateTimeOffset.UtcNow,
			Status = ScheduledPostStatus.Processing,
			Text = "example",
			DeliveryTrackingEnabled = true,
			TargetPlatforms = ["bluesky", "mastodon"],
			AttemptCount = 1
		};
		queue.GetDueForProcessingAsync(Arg.Any<DateTimeOffset>(), 1, Arg.Any<CancellationToken>()).Returns([record]);
		queue.TryClaimAsync("queued", Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(record);
		var processor = new ScheduledSocialPostProcessor(queue, _service, _store, Options.Create(new ScheduledSocialPostOptions()),
			NullLogger<ScheduledSocialPostProcessor>.Instance, _email, new PostHistoryWriter(_repository, NullLogger<PostHistoryWriter>.Instance, _store));
		SetResults(_mastodon, "RATE_LIMITED");

		await processor.ProcessDueAsync(1);

		AssertMastodonRetry();
	}

	private void AssertMastodonRetry()
	{
		var message = _messages.Single();
		message.ShouldContain($"POST /api/social-posts/history/{_history.Single().Id}/retry");
		message.ShouldContain("""{"platforms":["mastodon"]}""");
		message.ShouldNotContain("bluesky");
	}

	[Fact]
	public async Task SuppressesLegacySatelliteAlert_GivenRetryExhaustion()
	{
		var client = Substitute.For<INasaGibsClient>();
		client.GetSnapshotAsync(Arg.Any<GibsSnapshotRequest>(), Arg.Any<CancellationToken>())
			.Returns(new GibsSnapshotEntry([1], new DateOnly(2026, 12, 19), NasaGibsOptions.Noaa21, 100, 100, "image/jpeg"));
		var satellite = new NasaGibsPostService(client, _service, Options.Create(new NasaGibsOptions()),
			NullLogger<NasaGibsPostService>.Instance, _email);
		var handler = new SatelliteJobHandler(satellite, NullLogger<SatelliteJobHandler>.Instance);
		_job.JobType = handler.JobType;
		_job.ArgumentsJson = null;
		SetResults(_mastodon, "RATE_LIMITED");

		await Dispatcher(handler).RunDueJobsAsync();

		var message = _messages.Single();
		message.ShouldContain("satellite");
		message.ShouldContain(_history.Last().Id);
	}

	[Fact]
	public async Task OmitsRetryRequest_GivenMissingSnapshot()
	{
		_store.UploadAsync(Arg.Any<string>(), 0, Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
			.ThrowsAsync(new IOException("private storage error"));
		SetResults(_mastodon, "AUTH_FAILED");

		await Dispatcher().RunDueJobsAsync();

		var message = _messages.Single();
		message.ShouldContain(_history.Single().Id);
		message.ShouldContain("No history retry");
		message.ShouldNotContain("/retry");
		message.ShouldNotContain("private");
	}

	[Fact]
	public async Task ReportsFailureWithoutInventingId_GivenHistoryWriteFailure()
	{
		_repository.AddAsync(Arg.Any<PostHistoryDetails>(), Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("offline"));
		SetResults(_mastodon, "AUTH_FAILED");

		await Dispatcher().RunDueJobsAsync();

		var message = _messages.Single();
		message.ShouldContain("mastodon");
		message.ShouldContain("Posting history ID unavailable");
		message.ShouldNotContain("/api/");
		await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task StillReportsFinalDeliveryFailures_GivenRunHistoryOutage()
	{
		_runs.AddAsync(Arg.Any<JobRunRecord>(), Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("offline"));
		SetResults(_mastodon, "AUTH_FAILED");

		await Should.ThrowAsync<IOException>(() => Dispatcher().RunDueJobsAsync());

		_messages.Single().ShouldContain(_history.Single().Id);
		await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
		await _mastodon.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task PreservesPartialResult_GivenEmailFailure()
	{
		SetResults(_mastodon, "RATE_LIMITED");
		_email.SendPostFailureNotificationAsync(Arg.Any<string>(), Arg.Any<FailureEmailDetails>(),
			Arg.Any<IDictionary<string, string>>(), Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("SMTP unavailable"));

		await Dispatcher().RunDueJobsAsync();

		_job.LastRunStatus.ShouldBe(JobRunStatus.Succeeded);
		_job.LastRunError.ShouldNotBeNull().ShouldContain("mastodon");
		await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
		await _mastodon.ReceivedWithAnyArgs(3).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task ClaimsOnlyNewStableReleasesAndReusesContent_GivenRepeatedPollsAndRetries()
	{
		var reader = Substitute.For<IGitHubReleaseReader>();
		var claims = Substitute.For<IGitHubReleaseClaims>();
		var ids = new HashSet<long>();
		const string Repo = "example/demo";
		_job.CreatedAtUtc = DateTimeOffset.UtcNow.AddDays(-4);
		_job.JobType = "github-release";
		_job.ArgumentsJson = """{"repository":"example/demo"}""";
		GitHubRelease Release(int id)
		{
			return new GitHubRelease(id, $"v{id}", null, "New feature", $"https://github.com/{Repo}/releases/tag/v{id}",
				_job.CreatedAtUtc.AddDays(id - 2), id == 5);
		}
		reader.GetPublishedAsync(Repo, Arg.Any<CancellationToken>()).Returns([Release(5), Release(4), Release(3), Release(1)]);
		claims.GetClaimedAsync(Repo, Arg.Any<CancellationToken>()).Returns(ids);
		claims.TryClaimAsync(Repo, Arg.Any<long>(), Arg.Any<CancellationToken>()).Returns(call => ids.Add(call.Arg<long>()));
		SetResults(_mastodon, "RATE_LIMITED", null, null);
		var dispatcher = Dispatcher(new GitHubReleaseJobHandler(new GitHubReleaseService(reader, claims, _service, _cards)));

		await dispatcher.RunDueJobsAsync();
		ids.Single().ShouldBe(3);
		await dispatcher.RunDueJobsAsync();
		await dispatcher.RunDueJobsAsync();

		ids.Order().ShouldBe([3L, 4L]);
		_history.Select(p => p.Source).Distinct().Single().ShouldBe("github-release");
		_history.Select(p => p.Job!.Attempt).ShouldBe([1, 2, 1]);
		_history[0].Text.ShouldBe(_history[1].Text);
		_history[2].Text.ShouldContain("v4");
		await _blue.ReceivedWithAnyArgs(2).PostAsync(default!, default!, default);
		await _mastodon.ReceivedWithAnyArgs(3).PostAsync(default!, default!, default);
		_cards.ReceivedCalls().Count().ShouldBe(2);
		_messages.ShouldBeEmpty();
	}

	[Fact]
	public async Task KeepsReleaseClaimAndNotifies_GivenUnresolvedPlatform()
	{
		var reader = Substitute.For<IGitHubReleaseReader>();
		var claims = Substitute.For<IGitHubReleaseClaims>();
		_job.CreatedAtUtc = DateTimeOffset.UtcNow.AddDays(-1);
		_job.JobType = "github-release";
		_job.ArgumentsJson = """{"repository":"example/demo","platforms":["mastodon"]}""";
		reader.GetPublishedAsync("example/demo", Arg.Any<CancellationToken>()).Returns([
			new GitHubRelease(1, "v1", null, null, "https://github.com/example/demo/releases/tag/v1", DateTimeOffset.UtcNow, false)
		]);
		claims.GetClaimedAsync("example/demo", Arg.Any<CancellationToken>()).Returns(new HashSet<long>());
		claims.TryClaimAsync("example/demo", 1, Arg.Any<CancellationToken>()).Returns(true, false);
		SetResults(_mastodon, "RATE_LIMITED");
		var dispatcher = Dispatcher(new GitHubReleaseJobHandler(new GitHubReleaseService(reader, claims, _service, _cards)));

		await dispatcher.RunDueJobsAsync();
		await dispatcher.RunDueJobsAsync();

		_messages.Single().ShouldContain(_history.Last().Id);
		await _blue.DidNotReceiveWithAnyArgs().PostAsync(default!, default!, default);
		await _mastodon.ReceivedWithAnyArgs(3).PostAsync(default!, default!, default);
	}

	private JobDispatcher Dispatcher(IScheduledJobHandler? handler = null, PublishingGate? gate = null)
	{
		var service = new TipOfDayService(_tips, _service, Options.Create(new TipOfDayOptions()), NullLogger<TipOfDayService>.Instance);
		handler ??= new TipOfDayJobHandler(service, NullLogger<TipOfDayJobHandler>.Instance);
		return new JobDispatcher(_jobs, _runs, new JobHandlerRegistry([handler]), Options.Create(new JobSchedulerOptions()),
			gate is null ? TimeProvider.System : _clock, NullLogger<JobDispatcher>.Instance, _email, gate);
	}

	private JobDispatcher FeedDispatcher(bool reminders = false, PublishingGate? gate = null)
	{
		_job.JobType = "rss-promotion";
		_job.ArgumentsJson = null;
		return Dispatcher(new RssPromotionJobHandler(PromotionService(reminders), NullLogger<RssPromotionJobHandler>.Instance), gate);
	}

	private BlogPromotionOrchestrator PromotionService(bool reminders)
	{
		var options = Options.Create(new BlogPromotionOptions
		{
			FeedUrl = "https://example.org/feed",
			EnableReminderPosts = reminders,
			TableStorage = new BlogPromotionTableStorageOptions { ConnectionString = "UseDevelopmentStorage=true" }
		});
		return new BlogPromotionOrchestrator(_feed, _promotions, _service, options, NullLogger<BlogPromotionOrchestrator>.Instance, _email, _cards);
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
