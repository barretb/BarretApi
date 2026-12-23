using BarretApi.Core.Configuration;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using BarretApi.Core.Services.Jobs;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;

namespace BarretApi.Core.UnitTests.Services;

public sealed partial class JobDispatcher_PlatformRetries_Tests
{
	private JobDispatcher AnniversaryDispatcher(PublishingGate gate, string? arguments = null)
	{
		_job.JobType = "on-this-day";
		_job.ArgumentsJson = arguments;
		_job.TimeZoneId = "America/New_York";
		_clock.GetUtcNow().Returns(DateTimeOffset.Parse("2026-12-23T02:00:00Z"));
		_job.NextRunUtc = _clock.GetUtcNow().AddDays(-1);
		_repository.ListAsync(Arg.Any<PostHistoryQuery>(), Arg.Any<CancellationToken>()).Returns(new PostHistoryPage([], null));
		var archive = new RssRandomPostService(_feed, _service, NullLogger<RssRandomPostService>.Instance,
			new ArchiveCooldown(_repository), _clock, _cards);
		var options = Options.Create(new BlogPromotionOptions { FeedUrl = "https://example.org/feed" });
		var handler = new OnThisDayJobHandler(new OnThisDayService(archive, _service, options, _clock));
		return Dispatcher(handler, gate);
	}

	private static BlogFeedEntry AnniversaryArticle()
	{
		return new BlogFeedEntry
		{
			EntryIdentity = "article",
			CanonicalUrl = "https://example.org/article",
			Title = "Article",
			PublishedAtUtc = DateTimeOffset.Parse("2023-12-22T17:00:00Z")
		};
	}

	[Fact]
	public async Task UsesActualLocalDayAndOneSlot_GivenDelayedJobWithPlatformRetry()
	{
		var gate = CreateGate();
		var dispatcher = AnniversaryDispatcher(gate);
		_feed.ReadEntriesAsync("https://example.org/feed", Arg.Any<CancellationToken>()).Returns([AnniversaryArticle()]);
		SetResults(_mastodon, "RATE_LIMITED", null);

		await dispatcher.RunDueJobsAsync();

		_history.Count.ShouldBe(2);
		_history[0].Text.ShouldContain("On this day in 2023 (3 years ago)");
		_history[1].Text.ShouldBe(_history[0].Text);
		_history[0].Source.ShouldBe("on-this-day");
		_history[0].Job!.PublicationId.ShouldBe(_history[1].Job!.PublicationId);
		await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
		await _mastodon.ReceivedWithAnyArgs(2).PostAsync(default!, default!, default);
		(await gate.ReadAsync(default)).HoldReason(_clock.GetUtcNow()).ShouldBe("Spacing");
		(await dispatcher.RunDueJobsAsync()).ShouldBe(0);
		_job.LastRunStatus.ShouldBe(JobRunStatus.Succeeded);
	}

	[Fact]
	public async Task SkipsWithoutTakingSlot_GivenNoMatchingPublication()
	{
		var gate = CreateGate();
		var dispatcher = AnniversaryDispatcher(gate);
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);

		await dispatcher.RunDueJobsAsync();

		_job.LastRunStatus.ShouldBe(JobRunStatus.Succeeded);
		_history.ShouldBeEmpty();
		_messages.ShouldBeEmpty();
		(await gate.ReadAsync(default)).Last.ShouldBeNull();
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task AllowsOnlyPreview_GivenOvernightHold(bool preview)
	{
		var gate = CreateGate();
		var dispatcher = AnniversaryDispatcher(gate, preview ? """{"dryRun":true}""" : null);
		await gate.SetRulesAsync(new(15, 7, new(22, 0), new(7, 0), "UTC"), default);
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([AnniversaryArticle()]);

		(await dispatcher.RunDueJobsAsync()).ShouldBe(preview ? 1 : 0);

		_history.ShouldBeEmpty();
		(await gate.ReadAsync(default)).Last.ShouldBeNull();
		await _feed.ReceivedWithAnyArgs(preview ? 1 : 0).ReadEntriesAsync(default!, default);
	}

	[Theory]
	[InlineData("{\"previewDate\":\"2024-01-01\"}")]
	[InlineData("{\"timeZoneId\":\"America/New_York\"}")]
	[InlineData("{\"cooldownDays\":-1}")]
	[InlineData("{\"dryRun\":\"false\"}")]
	public void RejectsUnsafeJobArguments_GivenOnThisDayJob(string json)
	{
		OnThisDayJobHandler.ValidateArguments(json).ShouldNotBeNull();
	}
}
