using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;

namespace BarretApi.Core.UnitTests.Services;

public sealed class ActivityDigest_CheckAsync_Tests
{
	private readonly IPostHistoryRepository _history = Substitute.For<IPostHistoryRepository>();
	private readonly IJobRunRepository _runs = Substitute.For<IJobRunRepository>();
	private readonly IScheduledSocialPostRepository _queue = Substitute.For<IScheduledSocialPostRepository>();
	private readonly IScheduledJobRepository _jobs = Substitute.For<IScheduledJobRepository>();
	private readonly IEmailNotificationService _mail = Substitute.For<IEmailNotificationService>();
	private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
	private DateTimeOffset _now = new(2026, 12, 23, 13, 0, 0, TimeSpan.Zero);

	private ActivityDigest CreateDigest(int hour = 8)
	{
		_clock.GetUtcNow().Returns(_ => _now);
		var options = Options.Create(new EmailOptions
		{
			DailyDigestHourEastern = hour,
			Enabled = true,
			FromAddress = "",
			ToAddress = "",
			FromName = "",
			Username = "",
			Password = "",
			SmtpHost = ""
		});
		return new ActivityDigest(_history, _runs, _jobs, _queue, _mail, options, _clock);
	}

	private async Task<EmailReport> BuildReportAsync()
	{
		var args = _mail.ReceivedCalls().ShouldHaveSingleItem().GetArguments();
		var factory = (Func<CancellationToken, Task<EmailReport>>)args[1]!;
		return await factory(default);
	}

	[Theory]
	[InlineData(3, 9, 5, 23)]
	[InlineData(11, 2, 4, 25)]
	public async Task QueriesOneEasternCalendarDay_GivenClockChange(int month, int day, int startHour, int hours)
	{
		_now = new DateTimeOffset(2026, month, day, 13, 0, 0, TimeSpan.Zero);
		var start = new DateTimeOffset(2026, month, day - 1, startHour, 0, 0, TimeSpan.Zero);
		var until = start.AddHours(hours);
		_history.ListAsync(Arg.Any<PostHistoryQuery>(), default).Returns(new PostHistoryPage([], null));
		_queue.ListAsync(Arg.Any<ScheduledPostsQuery>()).Returns(new ScheduledPostsPage([], null));

		await CreateDigest().CheckAsync(default);
		var report = await BuildReportAsync();

		await _runs.Received(1).GetStartedBetweenAsync(start, until, default);
		await _history.Received(1).ListAsync(Arg.Is<PostHistoryQuery>(q =>
			q.From == start && q.To == until.AddTicks(-1)), default);
		report.Sections.First().Lines.First().ShouldStartWith("Publishing attempts · 0 total");
	}

	[Fact]
	public async Task IncludesAllPagesAndSeparatesRetries_GivenMixedResults()
	{
		var failed = new PostHistoryDetails
		{
			Id = "a",
			AttemptedAtUtc = _now.AddDays(-1),
			CompletedAtUtc = _now.AddDays(-1),
			Source = "post",
			Kind = "Automated",
			Status = "Partial",
			Text = "Example",
			Hashtags = [],
			Results = [new() { Platform = "mastodon", Success = true }, new() { Platform = "linkedin", Success = false }]
		};
		var retry = failed with
		{
			Id = "b",
			RetryOfId = failed.Id,
			Status = "Succeeded",
			Results = [new() { Platform = "linkedin", Success = true }]
		};
		_history.ListAsync(Arg.Any<PostHistoryQuery>(), default).Returns(
			new PostHistoryPage([retry], "next"), new PostHistoryPage([failed], null));
		_runs.GetStartedBetweenAsync(Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), default)
			.Returns([new JobRunRecord
			{
				RunId = "r", JobName = "rss", JobType = "rss-promotion", TriggerType = JobTriggerType.Scheduled,
				StartedAtUtc = _now.AddDays(-1), Status = JobRunStatus.Failed, AttemptCount = 2, ErrorMessage = "private"
			}]);
		_queue.ListAsync(Arg.Any<ScheduledPostsQuery>()).Returns(new ScheduledPostsPage([], "more"), new ScheduledPostsPage([
			new ScheduledSocialPostRecord
			{
				ScheduledPostId = "p", Text = "Coming up", ScheduledForUtc = _now.AddHours(2),
				Status = ScheduledPostStatus.Pending, CreatedAtUtc = _now
			}
		], null));
		_jobs.GetAllAsync().Returns([new ScheduledJobRecord
		{
			Name = "archive", DisplayName = "Archives", JobType = "rss-random", CronExpression = "0 9 * * *",
			IsEnabled = true, NextRunUtc = _now.AddHours(1)
		}]);

		await CreateDigest().CheckAsync(default);
		var report = await BuildReportAsync();

		var lines = string.Join(" ", report.Sections.SelectMany(s => s.Lines));
		lines.ShouldContain("Publishing attempts · 2 total · 1 retried");
		lines.ShouldContain("linkedin · 1 delivered, 1 failed");
		lines.ShouldContain("1 failed · 0 aborted · 1 used retries");
		lines.ShouldNotContain("private");
		report.Sections.Last().Lines.First().ShouldContain("Archives");
		report.Sections.Last().Lines.Last().ShouldContain("Coming up");
		await _queue.Received().ListAsync(Arg.Is<ScheduledPostsQuery>(q =>
			q.ContinuationToken == "more" && q.Status == ScheduledPostStatus.Pending && q.FromUtc == _now));
	}

	[Fact]
	public async Task RetriesFailedSendAndStopsAfterAcceptance_GivenMorningSchedule()
	{
		var digest = CreateDigest();
		_mail.SendReportAsync("daily-digest:2026-12-22", Arg.Any<Func<CancellationToken, Task<EmailReport>>>(),
			new DateTimeOffset(2026, 12, 24, 5, 0, 0, TimeSpan.Zero), default)
			.Returns(EmailDeliveryStatus.Failed, EmailDeliveryStatus.Accepted);
		_now = _now.AddMinutes(-1);
		await digest.CheckAsync(default);
		_now = _now.AddMinutes(1);
		await CreateDigest(-1).CheckAsync(default);
		_mail.ReceivedCalls().ShouldBeEmpty();

		await digest.CheckAsync(default);
		await digest.CheckAsync(default);
		await digest.CheckAsync(default);

		_mail.ReceivedCalls().Count().ShouldBe(2);
		_history.ReceivedCalls().ShouldBeEmpty();
	}
}
