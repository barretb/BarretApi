using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;

namespace BarretApi.Core.UnitTests.Services;

public sealed class SchedulerMonitor_InspectAsync_Tests
{
	private readonly IScheduledJobRepository _jobs = Substitute.For<IScheduledJobRepository>();
	private readonly IEmailNotificationService _mail = Substitute.For<IEmailNotificationService>();
	private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
	private DateTimeOffset _now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

	private SchedulerMonitor CreateMonitor(bool enabled = true, int tickSeconds = 30)
	{
		_clock.GetUtcNow().Returns(_ => _now);
		return new SchedulerMonitor(_jobs, Options.Create(new JobSchedulerOptions
		{
			Enabled = enabled,
			TickIntervalSeconds = tickSeconds
		}), _clock, _mail);
	}

	private ScheduledJobRecord Job(string name)
	{
		return new ScheduledJobRecord
		{
			Name = name,
			DisplayName = name,
			JobType = "tip-of-day",
			CronExpression = "0 12 * * *",
			IsEnabled = true,
			NextRunUtc = _now.AddHours(1)
		};
	}

	[Fact]
	public async Task ReportsActionableIssues_GivenMixedJobStates()
	{
		var monitor = CreateMonitor();
		var paused = Job("paused");
		paused.IsEnabled = false;
		paused.ConsecutiveFailureCount = 5;
		var disabled = Job("disabled");
		disabled.IsEnabled = false;
		disabled.AutoDisabled = true;
		var late = Job("late");
		late.NextRunUtc = _now.AddMinutes(-10);
		var missing = Job("missing");
		missing.NextRunUtc = null;
		var stalled = Job("stalled");
		stalled.RunState = JobRunState.Running;
		stalled.ClaimedAtUtc = _now.AddMinutes(-30);
		var active = Job("active");
		active.RunState = JobRunState.Running;
		active.ClaimedAtUtc = _now.AddMinutes(-5);
		active.NextRunUtc = _now.AddMinutes(-12);
		var failed = Job("failed");
		failed.ConsecutiveFailureCount = 3;
		_jobs.GetAllAsync().Returns([paused, disabled, late, missing, stalled, active, failed, Job("ok")]);

		var issues = await monitor.InspectAsync(default);

		issues.Select(i => i.Reason).ShouldBe(["AutoDisabled", "Overdue", "Overdue", "Stalled", "RepeatedFailures"]);
		await monitor.CheckAsync(default);
		await _mail.Received(1).SendReportAsync("job:failed", Arg.Any<Func<CancellationToken, Task<EmailReport>>>(), null, default);
	}

	[Fact]
	public async Task RetainsHeartbeatWarning_GivenUnavailableJobStorage()
	{
		var monitor = CreateMonitor();
		_now = _now.AddMinutes(10);
		_jobs.GetAllAsync().ThrowsAsync(new IOException("offline"));

		var issues = await monitor.InspectAsync(default);

		issues.Select(i => i.Reason).ShouldBe(["Heartbeat", "Storage"]);
	}

	[Fact]
	public void AllowsThreeTicksAndRecovers_GivenLongInterval()
	{
		var monitor = CreateMonitor(tickSeconds: 600);
		_now = _now.AddMinutes(29);
		monitor.Stalled.ShouldBeFalse();
		_now = _now.AddMinutes(1);
		monitor.Stalled.ShouldBeTrue();

		monitor.RecordSuccess();

		monitor.Stalled.ShouldBeFalse();
		monitor.LastTickUtc.ShouldBe(_now);
	}

	[Fact]
	public async Task IgnoresMissingTicks_GivenDisabledScheduler()
	{
		var monitor = CreateMonitor(enabled: false);
		_now = _now.AddDays(1);

		(await monitor.InspectAsync(default)).ShouldBeEmpty();
		monitor.Stalled.ShouldBeFalse();
		await _jobs.DidNotReceive().GetAllAsync();
	}
}
