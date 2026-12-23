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

public sealed partial class JobDispatcher_PlatformRetries_Tests
{
	private readonly TimeProvider _clock = Substitute.For<TimeProvider>();

	private PublishingGate CreateGate(int gap = 15, int days = 7)
	{
		_clock.GetUtcNow().Returns(DateTimeOffset.UtcNow);
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>())
			.Returns(new ImageData { Content = [3], AltText = "Hero", ContentType = "image/jpeg" });
		return new PublishingGate(new RuleStore(new(gap, days)), _clock);
	}

	private sealed class RuleStore(PublishingRules rules) : IPublishingRuleStore
	{
		private PublishingState _state = new(rules);
		private readonly Dictionary<string, PublishedLink> _links = [];

		public Task<PublishingState> ReadAsync(CancellationToken ct)
		{
			return Task.FromResult(_state);
		}

		public Task<PublishedLink?> FindAsync(string key, CancellationToken ct)
		{
			return Task.FromResult(_links.GetValueOrDefault(key));
		}

		public Task<bool> TrySaveAsync(PublishingState state, string? key, PublishedLink? replacement, CancellationToken ct)
		{
			if (state.Version != _state.Version)
			{
				return Task.FromResult(false);
			}
			_state = state with { Version = Guid.NewGuid().ToString() };
			if (replacement is not null)
			{
				_links[replacement.Key] = replacement;
			}
			else if (key is not null)
			{
				_links.Remove(key);
			}
			return Task.FromResult(true);
		}
	}

	[Fact]
	public async Task ChecksPauseOnceAndKeepsMaintenanceRunning_GivenSeveralDueJobs()
	{
		var store = Substitute.For<IPublishingRuleStore>();
		var gate = new PublishingGate(store, _clock);
		_clock.GetUtcNow().Returns(DateTimeOffset.UtcNow);
		store.ReadAsync(Arg.Any<CancellationToken>()).Returns(new PublishingState(new(), DateTimeOffset.UtcNow.AddHours(1)));
		var other = new ScheduledJobRecord { Name = "other", DisplayName = "Other", JobType = "satellite", CronExpression = "0 7 * * *" };
		var purge = new ScheduledJobRecord { Name = "cleanup", DisplayName = "Cleanup", JobType = "purge-job-runs", CronExpression = "0 1 * * *" };
		_jobs.GetDueAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns([_job, other, purge]);
		_jobs.TryClaimAsync(purge, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(true);
		var handler = Substitute.For<IScheduledJobHandler>();
		handler.JobType.Returns(purge.JobType);
		handler.ExecuteAsync(Arg.Any<JobExecutionContext>(), Arg.Any<CancellationToken>()).Returns(JobExecutionResult.Ok("done"));

		(await Dispatcher(handler, gate).RunDueJobsAsync()).ShouldBe(1);

		await store.Received(1).ReadAsync(Arg.Any<CancellationToken>());
		await _jobs.ReceivedWithAnyArgs(1).TryClaimAsync(default!, default, default);
		purge.LastRunStatus.ShouldBe(JobRunStatus.Succeeded);
	}

	[Fact]
	public async Task RechecksGap_GivenAnotherWorkerTookTheSlot()
	{
		var store = Substitute.For<IPublishingRuleStore>();
		var now = DateTimeOffset.UtcNow;
		_clock.GetUtcNow().Returns(now);
		var state = new PublishingState(new(15));
		store.ReadAsync(Arg.Any<CancellationToken>()).Returns(state, state, state with { Last = new("other", now) });
		store.TrySaveAsync(Arg.Any<PublishingState>(), null, null, Arg.Any<CancellationToken>()).Returns(false);

		await Dispatcher(gate: new PublishingGate(store, _clock)).RunDueJobsAsync();

		await store.Received(1).TrySaveAsync(Arg.Any<PublishingState>(), null, null, Arg.Any<CancellationToken>());
		await _jobs.Received(1).ReleaseClaimAsync(_job, Arg.Any<CancellationToken>());
		_history.ShouldBeEmpty();
		_messages.ShouldBeEmpty();
	}

	[Fact]
	public async Task KeepsOccurrenceAndAllowsManualRun_GivenPause()
	{
		var gate = CreateGate();
		var dispatcher = Dispatcher(gate: gate);
		var due = _job.NextRunUtc;
		await gate.SetPauseAsync(60, default);

		(await dispatcher.RunDueJobsAsync()).ShouldBe(0);
		await _jobs.DidNotReceiveWithAnyArgs().TryClaimAsync(default!, default, default);
		await dispatcher.RunManuallyAsync(_job.Name);

		_history.Count.ShouldBe(1);
		_job.NextRunUtc.ShouldBe(due);
		(await gate.ReadAsync(default)).Last.ShouldBeNull();
		await gate.SetPauseAsync(0, default);
		(await dispatcher.RunDueJobsAsync()).ShouldBe(1);
		_history.Count.ShouldBe(2);
	}

	[Fact]
	public async Task PreservesFailureStateAndOccurrence_GivenPauseDuringPreparation()
	{
		var store = Substitute.For<IPublishingRuleStore>();
		var state = new PublishingState(new());
		store.ReadAsync(Arg.Any<CancellationToken>()).Returns(state, state with { PausedUntilUtc = DateTimeOffset.UtcNow.AddMinutes(30) });
		var due = _job.NextRunUtc;
		_job.ConsecutiveFailureCount = 2;

		await Dispatcher(gate: new PublishingGate(store, TimeProvider.System)).RunDueJobsAsync();

		_history.ShouldBeEmpty();
		_job.ConsecutiveFailureCount.ShouldBe(2);
		_job.NextRunUtc.ShouldBe(due);
		await _jobs.Received(1).ReleaseClaimAsync(_job, Arg.Any<CancellationToken>());
		_messages.ShouldBeEmpty();
	}

	[Fact]
	public async Task KeepsOneSlotAcrossPlatformRetriesAndDefersNextArticle_GivenBusyFeed()
	{
		var gate = CreateGate();
		SetResults(_blue, "RATE_LIMITED", null);
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([Entry("a"), Entry("b")]);
		var dispatcher = FeedDispatcher(gate: gate);

		await dispatcher.RunDueJobsAsync();

		_history.Count.ShouldBe(2);
		_history.Select(h => h.Job!.Attempt).ShouldBe([1, 2]);
		_job.NextRunUtc!.Value.ShouldBeLessThanOrEqualTo(DateTimeOffset.UtcNow);
		await _promotions.ReceivedWithAnyArgs(1).TryReserveAsync(default!, default);
		(await dispatcher.RunDueJobsAsync()).ShouldBe(0);

		var last = (await gate.ReadAsync(default)).Last!;
		_clock.GetUtcNow().Returns(last.StartedUtc.AddMinutes(15));
		await dispatcher.RunDueJobsAsync();

		_history.Count.ShouldBe(3);
		_history[2].Text.ShouldNotBe(_history[0].Text);
		_job.NextRunUtc!.Value.ShouldBeGreaterThan(DateTimeOffset.UtcNow);
		_messages.ShouldBeEmpty();
	}

	[Theory]
	[InlineData("https://EXAMPLE.org/a/?utm_source=test#title", 1)]
	[InlineData("https://example.org/a?x=2", 2)]
	public async Task SharesUrlWindowAcrossFeeds_GivenDifferentEntryIds(string url, int count)
	{
		var gate = CreateGate(gap: 0);
		var second = new BlogFeedEntry
		{
			EntryIdentity = "b", CanonicalUrl = url, Title = "Second", PublishedAtUtc = DateTimeOffset.UtcNow
		};
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([Entry("a")], [second]);
		var dispatcher = FeedDispatcher(gate: gate);
		await dispatcher.RunDueJobsAsync();
		_job.ArgumentsJson = """{"feedUrl":"https://example.com/another"}""";
		await dispatcher.RunDueJobsAsync();

		_history.Count.ShouldBe(count);
		await _promotions.ReceivedWithAnyArgs(count).TryReserveAsync(default!, default);
		_clock.GetUtcNow().Returns(DateTimeOffset.UtcNow.AddDays(7));
		await dispatcher.RunDueJobsAsync();
		_history.Count.ShouldBe(count + 1);
	}

	[Fact]
	public async Task ExcludesRecentlyPromotedUrl_GivenArchiveJobWithoutArchiveCooldown()
	{
		var gate = CreateGate(gap: 0);
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([Entry("a")]);
		await FeedDispatcher(gate: gate).RunDueJobsAsync();
		_job.JobType = "rss-random";
		_job.ArgumentsJson = """{"feedUrl":"https://example.org/archive","cooldownDays":0}""";
		var archive = new RssRandomPostService(_feed, _service, NullLogger<RssRandomPostService>.Instance,
			new ArchiveCooldown(_repository), _clock, _cards);
		var handler = new RssRandomJobHandler(archive, Options.Create(new BlogPromotionOptions()), NullLogger<RssRandomJobHandler>.Instance);

		await Dispatcher(handler, gate).RunDueJobsAsync();

		_history.Count.ShouldBe(1);
		_job.LastRunStatus.ShouldBe(JobRunStatus.Succeeded);
	}

	[Fact]
	public async Task AllowsOriginalReminder_GivenActiveWindow()
	{
		var gate = CreateGate(gap: 0);
		var entry = Entry("a");
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([entry], []);
		await FeedDispatcher(gate: gate).RunDueJobsAsync();
		_promotions.GetAllAsync(Arg.Any<CancellationToken>()).Returns([new BlogPostPromotionRecord
		{
			EntryIdentity = "a", FeedUrl = "https://example.org/feed", Title = "a",
			CanonicalUrl = entry.CanonicalUrl, PublishedAtUtc = DateTimeOffset.UtcNow.AddDays(-3),
			InitialPostStatus = PostAttemptStatus.Succeeded, InitialPostSucceededAtUtc = DateTimeOffset.UtcNow.AddDays(-2)
		}]);

		await FeedDispatcher(true, gate).RunDueJobsAsync();

		_history.Select(h => h.Source).ShouldBe(["rss-promotion", "rss-reminder"]);
	}

	[Theory]
	[InlineData("AUTH_FAILED", false)]
	[InlineData("UNKNOWN_ERROR", true)]
	public async Task RetainsSlotOnlyForUncertainDelivery_GivenNoSuccess(string error, bool keep)
	{
		var gate = CreateGate();
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([Entry("a")]);
		SetResults(_blue, error);
		SetResults(_mastodon, error);

		await FeedDispatcher(gate: gate).RunDueJobsAsync();

		((await gate.ReadAsync(default)).Last is not null).ShouldBe(keep);
		SetResults(_blue, (string?)null);
		await gate.SetRulesAsync(new(0, 7), default);
		await FeedDispatcher(gate: gate).RunDueJobsAsync();
		_history.Count.ShouldBe(keep ? 1 : 2);
	}

	[Theory]
	[InlineData("process-scheduled-posts", null)]
	[InlineData("purge-job-runs", null)]
	[InlineData("github-release", "{\"dryRun\":true}")]
	[InlineData("rss-random", "{\"dryRun\":true}")]
	public async Task StillDispatchesExemptJobs_GivenPause(string type, string? args)
	{
		var gate = CreateGate();
		await gate.SetPauseAsync(60, default);
		_job.JobType = type;
		_job.ArgumentsJson = args;
		var handler = Substitute.For<IScheduledJobHandler>();
		handler.JobType.Returns(type);
		handler.ExecuteAsync(Arg.Any<JobExecutionContext>(), Arg.Any<CancellationToken>()).Returns(JobExecutionResult.Ok("done"));

		(await Dispatcher(handler, gate).RunDueJobsAsync()).ShouldBe(1);
		_job.LastRunStatus.ShouldBe(JobRunStatus.Succeeded);
	}

	[Fact]
	public async Task SuppressesOnlyExpectedOverdueWarnings_GivenHold()
	{
		var gate = CreateGate();
		await gate.SetPauseAsync(60, default);
		_job.NextRunUtc = DateTimeOffset.UtcNow.AddDays(-1);
		_jobs.GetAllAsync(Arg.Any<CancellationToken>()).Returns([_job]);
		var monitor = new SchedulerMonitor(_jobs, Options.Create(new JobSchedulerOptions { Enabled = true }), _clock, _email, gate);

		(await monitor.InspectAsync(default)).ShouldBeEmpty();
		_job.ConsecutiveFailureCount = 3;
		(await monitor.InspectAsync(default)).Single().Reason.ShouldBe("RepeatedFailures");
		_job.JobType = "process-scheduled-posts";
		(await monitor.InspectAsync(default)).Single().Reason.ShouldBe("Overdue");
	}
}
