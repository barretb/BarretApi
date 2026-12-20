using System.Text.Json;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using BarretApi.Core.Services.Jobs;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;

namespace BarretApi.Core.UnitTests.Services;

public sealed class HistoryRetryService_RetryAsync_Tests
{
	private readonly IPostHistoryRepository _history = Substitute.For<IPostHistoryRepository>();
	private readonly IScheduledPostImageStore _store = Substitute.For<IScheduledPostImageStore>();
	private readonly IScheduledSocialPostRepository _scheduled = Substitute.For<IScheduledSocialPostRepository>();
	private readonly IBlogPostPromotionRepository _promotions = Substitute.For<IBlogPostPromotionRepository>();
	private readonly IImageDownloadService _downloads = Substitute.For<IImageDownloadService>();
	private readonly ISocialPlatformClient _blue = Client("bluesky");
	private readonly ISocialPlatformClient _mastodon = Client("mastodon");
	private readonly Dictionary<string, PostHistoryDetails> _posts = [];
	private readonly Dictionary<string, byte[]> _snapshots = [];
	private readonly SocialPostService _service;
	private readonly HistoryRetryService _retry;
	private readonly PostHistoryWriter _writer;

	public HistoryRetryService_RetryAsync_Tests()
	{
		_store.UploadAsync(Arg.Any<string>(), 0, Arg.Any<byte[]>(), "application/json", Arg.Any<CancellationToken>())
			.Returns(c =>
			{
				_snapshots[(string)c[0]] = c.Arg<byte[]>();
				return (string)c[0];
			});
		_store.DownloadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(c => _snapshots[c.Arg<string>()]);
		_history.AddAsync(Arg.Do<PostHistoryDetails>(p => _posts.Add(p.Id, p)), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
		_history.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(c => _posts.GetValueOrDefault(c.Arg<string>()));
		_history.TryClaimRetryAsync(Arg.Any<PostHistoryDetails>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
			.Returns(c =>
			{
				var post = c.Arg<PostHistoryDetails>();
				_posts[post.Id] = post with
				{
					RetryablePlatforms = post.RetryablePlatforms!.Except(c.Arg<IReadOnlyList<string>>(), StringComparer.OrdinalIgnoreCase).ToArray()
				};
				return true;
			});
		var resizer = Substitute.For<IImageResizer>();
		resizer.ResizeToFit(Arg.Any<byte[]>(), Arg.Any<long>(), Arg.Any<long?>()).Returns(c => c.Arg<byte[]>());
		_writer = new PostHistoryWriter(_history, NullLogger<PostHistoryWriter>.Instance, _store);
		_service = new SocialPostService([_blue, _mastodon], new TextShorteningService(), new TextSplitterService(),
			_downloads, resizer, new HashtagService(), NullLogger<SocialPostService>.Instance, history: _writer);
		_retry = new HistoryRetryService(_history, _store, _service, _writer,
			new HistoryRetrySources(_scheduled, _promotions, Substitute.For<ITipOfDayRepository>()),
			NullLogger<HistoryRetryService>.Instance);
	}

	[Fact]
	public async Task ShowsStoredContentWithoutClaimingOrUploading_GivenUncertainFailure()
	{
		Fail(_mastodon, "PLATFORM_ERROR");
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>()).Returns(
			new ImageData { Content = [4, 5], ContentType = "image/jpeg", AltText = "Second", FileName = "private.jpg" });
		await _service.PostAsync(new SocialPost
		{
			Text = "Line 1\nLine 2",
			Hashtags = ["dotnet"],
			Images = [new ImageData { Content = [7, 8], ContentType = "image/jpeg", AltText = "First" }],
			ImageUrls = [new ImageUrl { Url = "https://private.example.org/", AltText = "Second" }]
		});
		var id = _posts.Keys.Single();
		_mastodon.ClearReceivedCalls();
		_downloads.ClearReceivedCalls();
		_history.ClearReceivedCalls();

		var segments = await _retry.PreviewAsync(id, "mastodon", default);

		var segment = segments.ShouldNotBeNull().Single();
		segment.Text.ShouldBe("Line 1\nLine 2 #dotnet");
		segment.Images.Select(i => i.AltText).ShouldBe(new[] { "First", "Second" });
		segment.Images[0].Jpeg.ShouldBe(new byte[] { 7, 8 });
		segment.Images[1].Jpeg.ShouldBe(new byte[] { 4, 5 });
		JsonSerializer.Serialize(segments).ShouldNotContain("private");
		await _mastodon.DidNotReceiveWithAnyArgs().GetConfigurationAsync(default);
		await _mastodon.DidNotReceiveWithAnyArgs().UploadImageAsync(default!, default);
		await _mastodon.DidNotReceiveWithAnyArgs().PostAsync(default!, default!, default);
		await _mastodon.DidNotReceiveWithAnyArgs().PostThreadAsync(default!, default);
		_downloads.ReceivedCalls().ShouldBeEmpty();
		await _history.DidNotReceiveWithAnyArgs().TryClaimRetryAsync(default!, default!, default);
		await _history.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
		(await _retry.PreviewAsync(id, "bluesky", default)).ShouldBeNull();
		(await _retry.RetryAsync(new(id, ["mastodon"], false), default)).Conflict.ShouldNotBeNull();
		Succeed(_mastodon);
		(await _retry.RetryAsync(new(id, ["mastodon"], true), default)).Post!.Status.ShouldBe("Succeeded");
		(await _retry.PreviewAsync(id, "mastodon", default)).ShouldBeNull();
	}

	[Fact]
	public async Task ShowsImagesOnlyOnFirstPart_GivenAutomaticThread()
	{
		_blue.PostThreadAsync(Arg.Any<IReadOnlyList<ThreadSegmentPost>>(), Arg.Any<CancellationToken>()).Returns(
			[new PlatformPostResult { Platform = "bluesky", Success = false, ErrorCode = "RATE_LIMITED" }]);
		await _service.PostAsync(new SocialPost
		{
			Text = new string('a', 430),
			AutoThread = true,
			TargetPlatforms = ["bluesky"],
			Images = [new ImageData { Content = [7], ContentType = "image/jpeg", AltText = "Cover" }]
		});
		var sent = _blue.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(ISocialPlatformClient.PostThreadAsync));
		var original = (IReadOnlyList<ThreadSegmentPost>)sent.GetArguments()[0]!;

		var preview = await _retry.PreviewAsync(_posts.Keys.Single(), "bluesky", default);

		preview.ShouldNotBeNull().Count.ShouldBeGreaterThan(1);
		preview.Select(s => s.Text).ShouldBe(original.Select(s => s.Text));
		preview[0].Images.Single().AltText.ShouldBe("Cover");
		preview.Skip(1).ShouldAllBe(part => part.Images.Count == 0);
	}

	[Fact]
	public async Task RestoresPreparedTextAndImageOnce_GivenPartialSuccess()
	{
		var image = new ImageData { Content = [7, 8, 9], AltText = "original", ContentType = "image/jpeg" };
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>()).Returns(image);
		Fail(_mastodon);
		await _service.PostAsync(new SocialPost
		{
			Text = "original",
			Hashtags = ["dotnet"],
			ImageUrls = [new ImageUrl { Url = "https://private/", AltText = "original" }]
		});
		image.Content[0] = 0;
		var first = _posts.Values.Single();
		first.RetryablePlatforms!.Single().ShouldBe("mastodon");
		JsonSerializer.Serialize(first).ShouldNotContain("private");
		_mastodon.GetConfigurationAsync(Arg.Any<CancellationToken>()).Returns(new PlatformConfiguration { Name = "mastodon", MaxCharacters = 5 });
		Succeed(_mastodon);
		var command = new RetryHistoryCommand(first.Id, ["Mastodon"], false);

		var result = await _retry.RetryAsync(command, default);
		var repeated = await _retry.RetryAsync(command, default);

		repeated.Conflict.ShouldNotBeNull();
		var post = result.Post.ShouldNotBeNull();
		post.RetryOfId.ShouldBe(first.Id);
		post.Results.Single().Platform.ShouldBe("mastodon");
		post.Results.Single().PublishedText.ShouldBe("original #dotnet");
		post.Status.ShouldBe("Succeeded");
		_posts.Count.ShouldBe(2);
		await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
		await _mastodon.Received(1).UploadImageAsync(Arg.Is<ImageData>(i => i != null && i != image && i.Content[0] == 7 && i.AltText == "original"), Arg.Any<CancellationToken>());
		await _downloads.ReceivedWithAnyArgs(1).DownloadAsync(default!, default);
	}

	[Fact]
	public async Task RequiresNewAttemptId_GivenAnotherFailure()
	{
		Fail(_mastodon);
		Fail(_blue);
		await _service.PostAsync(new SocialPost { Text = "test" });
		var id = _posts.Keys.Single();
		var command = new RetryHistoryCommand(id, ["mastodon"], false);

		var result = await _retry.RetryAsync(command, default);
		var child = result.Post.ShouldNotBeNull();
		child.Status.ShouldBe("Failed");
		(await _retry.RetryAsync(command, default)).Conflict.ShouldNotBeNull();
		Succeed(_mastodon);
		(await _retry.RetryAsync(command with { Id = child.Id }, default)).Post!.Status.ShouldBe("Succeeded");

		_posts[id].RetryablePlatforms!.Single().ShouldBe("bluesky");
		await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
		await _mastodon.ReceivedWithAnyArgs(3).PostAsync(default!, default!, default);
	}

	[Theory]
	[InlineData("bluesky")]
	[InlineData("linkedin")]
	[InlineData("mastodon")]
	public async Task RejectsEntireRequest_GivenSuccessUnknownOrDuplicate(string extra)
	{
		Fail(_mastodon);
		await _service.PostAsync(new SocialPost { Text = "test" });

		var result = await _retry.RetryAsync(new(_posts.Keys.Single(), ["mastodon", extra], true), default);

		result.Conflict.ShouldNotBeNull();
		await _history.DidNotReceiveWithAnyArgs().TryClaimRetryAsync(default!, default!, default);
		await _mastodon.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task RequiresVerification_GivenAnUncertainProviderResponse()
	{
		Fail(_blue, "PLATFORM_ERROR");
		await _service.PostAsync(new SocialPost { Text = "test" });
		var command = new RetryHistoryCommand(_posts.Keys.Single(), ["bluesky"], false);
		Succeed(_blue);

		(await _retry.RetryAsync(command, default)).Conflict.ShouldNotBeNull();
		(await _retry.RetryAsync(command with { ConfirmNotPublished = true }, default)).Post!.Status.ShouldBe("Succeeded");

		await _blue.ReceivedWithAnyArgs(2).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task RejectsPartialThread_GivenExplicitConfirmation()
	{
		_blue.PostThreadAsync(Arg.Any<IReadOnlyList<ThreadSegmentPost>>(), Arg.Any<CancellationToken>()).Returns(
			[new PlatformPostResult { Platform = "bluesky", Success = true },
				new PlatformPostResult { Platform = "bluesky", Success = false, ErrorCode = "RATE_LIMITED" }]);
		await _service.PostAsync(new SocialPost { Text = new string('x', 400), AutoThread = true, TargetPlatforms = ["bluesky"] });

		var result = await _retry.RetryAsync(new(_posts.Keys.Single(), ["bluesky"], true), default);

		result.Conflict.ShouldNotBeNull();
		await _blue.ReceivedWithAnyArgs(1).PostThreadAsync(default!, default);
	}

	[Fact]
	public async Task SkipsDelivery_GivenLostClaim()
	{
		Fail(_mastodon);
		await _service.PostAsync(new SocialPost { Text = "test" });
		_history.TryClaimRetryAsync(Arg.Any<PostHistoryDetails>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(false);

		var result = await _retry.RetryAsync(new(_posts.Keys.Single(), ["mastodon"], false), default);

		result.Conflict.ShouldNotBeNull();
		await _mastodon.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task RefusesTextOnlyFallback_GivenMissingImageSnapshot()
	{
		Fail(_mastodon);
		await _service.PostAsync(new SocialPost { Text = "test", Images = [new ImageData { Content = [1], ContentType = "image/png", AltText = "test" }] });
		_snapshots.Clear();

		(await _retry.PreviewAsync(_posts.Keys.Single(), "mastodon", default)).ShouldBeNull();
		var result = await _retry.RetryAsync(new(_posts.Keys.Single(), ["mastodon"], true), default);

		result.Conflict.ShouldNotBeNull();
		await _history.DidNotReceiveWithAnyArgs().TryClaimRetryAsync(default!, default!, default);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CoordinatesWithLiveQueue_GivenScheduledFailure(bool recovered)
	{
		var now = DateTimeOffset.UtcNow;
		var item = new ScheduledSocialPostRecord
		{
			ScheduledPostId = "queued",
			Text = "test",
			TargetPlatforms = ["bluesky", "mastodon"],
			Status = ScheduledPostStatus.Processing,
			ImageUrls = [new ImageUrl { Url = "https://example.org/live.jpg", AltText = "live" }],
			ScheduledForUtc = now,
			CreatedAtUtc = now,
			AttemptCount = 1,
			DeliveryTrackingEnabled = true
		};
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>()).Returns(
			new ImageData { Content = [1], AltText = "live", ContentType = "image/jpeg" },
			new ImageData { Content = [2], AltText = "live", ContentType = "image/jpeg" });
		_scheduled.GetDueForProcessingAsync(Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([item]);
		_scheduled.TryClaimAsync("queued", Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(item);
		_scheduled.GetByIdAsync("queued", Arg.Any<CancellationToken>()).Returns(item);
		_scheduled.TryUpdateAsync(item, Arg.Any<CancellationToken>()).Returns(true);
		Fail(_mastodon);
		var processor = new ScheduledSocialPostProcessor(_scheduled, _service, _store, Options.Create(new ScheduledSocialPostOptions()),
			NullLogger<ScheduledSocialPostProcessor>.Instance, history: _writer);
		await processor.ProcessDueAsync(1);
		if (recovered)
		{
			item.Status = ScheduledPostStatus.Published;
		}
		Succeed(_mastodon);

		var preview = await _retry.PreviewAsync(_posts.Keys.Single(), "mastodon", default);
		if (recovered)
		{
			preview.ShouldBeNull();
		}
		else
		{
			preview.ShouldNotBeNull().Single().Images.Single().Jpeg.ShouldBe(new byte[] { 2 });
		}
		await _scheduled.DidNotReceiveWithAnyArgs().TryUpdateAsync(default!, default);
		var result = await _retry.RetryAsync(new(_posts.Keys.Single(), ["mastodon"], false), default);

		item.Status.ShouldBe(ScheduledPostStatus.Published);
		if (recovered)
		{
			result.Conflict.ShouldNotBeNull();
			await _mastodon.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
		}
		else
		{
			result.Post!.ScheduledAttempt.ShouldBe(2);
			await _mastodon.Received(2).UploadImageAsync(Arg.Is<ImageData>(i => i != null && i.Content[0] == 2), Arg.Any<CancellationToken>());
			await _downloads.ReceivedWithAnyArgs(2).DownloadAsync(default!, default);
			item.DeliveryResults.Count.ShouldBe(2);
			item.DeliveryResults.ShouldAllBe(r => r.Success);
		}
		await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task AllowsOnlyReconstructableLegacyPosts_GivenMissingSnapshotMetadata()
	{
		Fail(_mastodon);
		await _service.PostAsync(new SocialPost { Text = "original", TargetPlatforms = ["mastodon"] });
		var legacy = _posts.Values.Single() with { RetryBlob = null, RetryablePlatforms = null };
		var command = new RetryHistoryCommand(legacy.Id, ["mastodon"], true);
		Succeed(_mastodon);

		_posts[legacy.Id] = legacy with { Kind = "Automated" };
		(await _retry.RetryAsync(command, default)).Conflict.ShouldNotBeNull();
		_posts[legacy.Id] = legacy with { ImageCount = 1 };
		(await _retry.RetryAsync(command, default)).Conflict.ShouldNotBeNull();
		_posts[legacy.Id] = legacy;
		(await _retry.PreviewAsync(legacy.Id, "mastodon", default)).ShouldNotBeNull().Single().Text.ShouldBe("original");
		(await _retry.RetryAsync(command, default)).Post!.Status.ShouldBe("Succeeded");

		await _mastodon.ReceivedWithAnyArgs(2).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task PreservesUnselectedFailures_GivenSeparateScheduledRetries()
	{
		var now = DateTimeOffset.UtcNow;
		var failed = new[] { "bluesky", "mastodon" };
		var item = new ScheduledSocialPostRecord
		{
			ScheduledPostId = "queued",
			Text = "test",
			TargetPlatforms = failed,
			Status = ScheduledPostStatus.Failed,
			ScheduledForUtc = now,
			CreatedAtUtc = now,
			AttemptCount = 1,
			DeliveryTrackingEnabled = true,
			DeliveryResults = failed.Select(p => new PlatformPostResult { Platform = p, Success = false, ErrorCode = "AUTH_FAILED" }).ToList()
		};
		_posts["old"] = new PostHistoryDetails
		{
			Id = "old",
			Kind = "Scheduled",
			Source = "post",
			ScheduledPostId = "queued",
			ScheduledAttempt = 1,
			Status = "Failed",
			Text = "test",
			AttemptedAtUtc = now,
			CompletedAtUtc = now,
			Hashtags = [],
			Results = failed.Select(p => new PostDeliveryDetails { Platform = p, Success = false, ErrorCode = "AUTH_FAILED" }).ToList()
		};
		_scheduled.GetByIdAsync("queued", Arg.Any<CancellationToken>()).Returns(item);
		_scheduled.TryUpdateAsync(item, Arg.Any<CancellationToken>()).Returns(true);

		(await _retry.RetryAsync(new("old", ["bluesky"], false), default)).Post!.ScheduledAttempt.ShouldBe(2);
		(await _retry.RetryAsync(new("old", ["mastodon"], false), default)).Post!.ScheduledAttempt.ShouldBe(3);

		item.Status.ShouldBe(ScheduledPostStatus.Published);
		await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
		await _mastodon.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task OnlyOffersFinalFailure_GivenAutomatedRetries()
	{
		var job = new ScheduledJobRecord
		{
			Name = "daily",
			DisplayName = "Daily",
			JobType = "tip-of-day",
			CronExpression = "0 12 * * *",
			ArgumentsJson = """{"category":"dotnet"}""",
			IsEnabled = true,
			NextRunUtc = DateTimeOffset.UtcNow,
			MaxRetryCount = 1,
			RetryBaseDelaySeconds = 0
		};
		var jobs = Substitute.For<IScheduledJobRepository>();
		jobs.GetDueAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns([job]);
		jobs.TryClaimAsync(job, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(true);
		var tips = Substitute.For<ITipOfDayRepository>();
		tips.GetEligibleByCategoryAsync("dotnet", Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
			.Returns([new TipOfDayRecord { TipId = "1", Category = "dotnet", Tip = "Original tip" }]);
		var service = new TipOfDayService(tips, _service, Options.Create(new TipOfDayOptions()), NullLogger<TipOfDayService>.Instance);
		var handler = new TipOfDayJobHandler(service, NullLogger<TipOfDayJobHandler>.Instance);
		var dispatcher = new JobDispatcher(jobs, Substitute.For<IJobRunRepository>(), new JobHandlerRegistry([handler]),
			Options.Create(new JobSchedulerOptions()), TimeProvider.System, NullLogger<JobDispatcher>.Instance);
		Fail(_mastodon, "RATE_LIMITED");
		await dispatcher.RunDueJobsAsync();
		var first = _posts.Values.Single(p => p.Job!.Attempt == 1);
		var last = _posts.Values.Single(p => p.Job!.Attempt == 2);
		Succeed(_mastodon);

		(await _retry.RetryAsync(new(first.Id, ["mastodon"], true), default)).Conflict.ShouldNotBeNull();
		var result = await _retry.RetryAsync(new(last.Id, ["mastodon"], false), default);

		result.Post!.Job!.PublicationId.ShouldBe(first.Job!.PublicationId);
		result.Post.Job.Trigger.ShouldBe("HistoryRetry");
		result.Post.Text.ShouldBe(first.Text);
		await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
		await _mastodon.ReceivedWithAnyArgs(3).PostAsync(default!, default!, default);
		await tips.ReceivedWithAnyArgs(1).GetEligibleByCategoryAsync(default!, default, default);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChecksFeedStateBeforeSending_GivenAnRssFailure(bool newerRun)
	{
		var feed = Substitute.For<IBlogFeedReader>();
		feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([new BlogFeedEntry
		{
			EntryIdentity = "news", Title = "First", CanonicalUrl = "https://example.org/news", PublishedAtUtc = DateTimeOffset.UtcNow
		}]);
		BlogPostPromotionRecord? saved = null;
		_promotions.GetByEntryIdentityAsync("news", Arg.Any<CancellationToken>()).Returns(_ => saved);
		_promotions.TryReserveAsync(Arg.Any<BlogPostPromotionRecord>(), Arg.Any<CancellationToken>()).Returns(true);
		_promotions.UpsertAsync(Arg.Do<BlogPostPromotionRecord>(p => saved = p), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
		var options = Options.Create(new BlogPromotionOptions
		{
			FeedUrl = "https://example.org/feed",
			TableStorage = new() { ConnectionString = "UseDevelopmentStorage=true" }
		});
		var promotion = new BlogPromotionOrchestrator(feed, _promotions, _service, options, NullLogger<BlogPromotionOrchestrator>.Instance);
		Fail(_blue);
		Fail(_mastodon);
		await promotion.RunAsync();
		if (newerRun)
		{
			saved!.InitialRunId = "different";
		}
		Succeed(_blue);

		var result = await _retry.RetryAsync(new(_posts.Keys.Single(), ["bluesky"], false), default);

		if (newerRun)
		{
			result.Conflict.ShouldNotBeNull();
			await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
		}
		else
		{
			result.Post!.Status.ShouldBe("Succeeded");
			saved!.InitialPostStatus.ShouldBe(PostAttemptStatus.Succeeded);
			await promotion.RunAsync();
			await _blue.ReceivedWithAnyArgs(2).PostAsync(default!, default!, default);
		}
	}

	[Fact]
	public async Task PreservesSegments_GivenAnUnpublishedExplicitThread()
	{
		_blue.PostThreadAsync(Arg.Any<IReadOnlyList<ThreadSegmentPost>>(), Arg.Any<CancellationToken>()).Returns(
			[new PlatformPostResult { Platform = "bluesky", Success = false, ErrorCode = "AUTH_FAILED" },
				new PlatformPostResult { Platform = "bluesky", Success = false, ErrorCode = "THREAD_BROKEN" }]);
		await _service.PostThreadAsync(new SocialThread
		{
			TargetPlatforms = ["bluesky"],
			Segments = [new ThreadPost { Text = "first", Hashtags = ["test"] }, new ThreadPost
			{
				Text = "second",
				Images = [new ImageData { Content = [3], ContentType = "image/jpeg", AltText = "Second part" }]
			}]
		});
		var preview = await _retry.PreviewAsync(_posts.Keys.Single(), "bluesky", default);
		preview.ShouldNotBeNull().Select(p => p.Text).ShouldBe(new[] { "first #test", "second" });
		preview[0].Images.ShouldBeEmpty();
		preview[1].Images.Single().AltText.ShouldBe("Second part");
		_blue.PostThreadAsync(Arg.Any<IReadOnlyList<ThreadSegmentPost>>(), Arg.Any<CancellationToken>()).Returns(
			[new PlatformPostResult { Platform = "bluesky", Success = true, PostId = "one" },
				new PlatformPostResult { Platform = "bluesky", Success = true, PostId = "two" }]);

		var result = await _retry.RetryAsync(new(_posts.Keys.Single(), ["bluesky"], false), default);

		result.Post!.Results.Single().Segments!.Count.ShouldBe(2);
		await _blue.Received(2).PostThreadAsync(Arg.Is<IReadOnlyList<ThreadSegmentPost>>(s => s != null
			&& s[0].Text == "first #test" && s[1].Text == "second"), Arg.Any<CancellationToken>());
	}

	private static ISocialPlatformClient Client(string name)
	{
		var client = Substitute.For<ISocialPlatformClient>();
		client.PlatformName.Returns(name);
		client.GetConfigurationAsync(Arg.Any<CancellationToken>()).Returns(new PlatformConfiguration { Name = name, MaxCharacters = 300 });
		client.UploadImageAsync(Arg.Any<ImageData>(), Arg.Any<CancellationToken>()).Returns(new UploadedImage { PlatformImageId = "id", AltText = "alt" });
		Succeed(client);
		return client;
	}

	private static void Fail(ISocialPlatformClient client, string code = "AUTH_FAILED")
	{
		var name = client.PlatformName;
		client.PostAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<UploadedImage>>(), Arg.Any<CancellationToken>())
			.Returns(new PlatformPostResult { Platform = name, Success = false, ErrorCode = code });
	}

	private static void Succeed(ISocialPlatformClient client)
	{
		var name = client.PlatformName;
		client.PostAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<UploadedImage>>(), Arg.Any<CancellationToken>())
			.Returns(new PlatformPostResult { Platform = name, Success = true, PostId = "success" });
	}
}
