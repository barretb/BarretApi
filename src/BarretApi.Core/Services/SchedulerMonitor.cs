using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using Microsoft.Extensions.Options;

namespace BarretApi.Core.Services;

public sealed record SchedulerIssue(string? JobName, string Reason, string Message);

public sealed class SchedulerMonitor(IScheduledJobRepository jobs, IOptions<JobSchedulerOptions> options,
	TimeProvider clock, IEmailNotificationService email, PublishingGate? publishingGate = null)
{
	private readonly PublishingGate? _gate = publishingGate;
	private readonly IScheduledJobRepository _jobs = jobs;
	private readonly JobSchedulerOptions _options = options.Value;
	private readonly TimeProvider _clock = clock;
	private readonly IEmailNotificationService _email = email;
	private readonly DateTimeOffset _started = clock.GetUtcNow();
	private readonly TimeSpan _grace = TimeSpan.FromSeconds(Math.Max(600, 3 * options.Value.TickIntervalSeconds));
	private long _lastTick;

	public bool Enabled => _options.Enabled;
	public DateTimeOffset? LastTickUtc
	{
		get
		{
			var ticks = Interlocked.Read(ref _lastTick);
			return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
		}
	}

	public bool Stalled => Enabled && _clock.GetUtcNow() - (LastTickUtc ?? _started) >= _grace;

	public void RecordSuccess()
	{
		Interlocked.Exchange(ref _lastTick, _clock.GetUtcNow().UtcTicks);
	}

	public async Task<IReadOnlyList<SchedulerIssue>> InspectAsync(CancellationToken ct)
	{
		if (!Enabled)
		{
			return [];
		}

		var issues = new List<SchedulerIssue>();
		if (Stalled)
		{
			issues.Add(new(null, "Heartbeat", $"No scheduler pass has completed successfully for at least {_grace.TotalMinutes:0.#} minutes."));
		}

		IReadOnlyList<ScheduledJobRecord> jobs;
		try
		{
			jobs = await _jobs.GetAllAsync(ct);
		}
		catch (Exception) when (issues.Count > 0 && !ct.IsCancellationRequested)
		{
			// Still deliver the heartbeat warning if job storage is what stopped the dispatcher.
			issues.Add(new(null, "Storage", "Unable to read job definitions."));
			return issues;
		}

		var now = _clock.GetUtcNow();
		var held = _gate is not null && (await _gate.ReadAsync(ct)).HoldReason(now) is not null;
		foreach (var job in jobs)
		{
			if (InspectJob(job, now, held) is { } issue)
			{
				issues.Add(issue);
			}
		}
		return issues;
	}

	private SchedulerIssue? InspectJob(ScheduledJobRecord job, DateTimeOffset now, bool held)
	{
		if (job.RunState == JobRunState.Running &&
			(job.ClaimedAtUtc is null || now - job.ClaimedAtUtc >= TimeSpan.FromMinutes(_options.ClaimTimeoutMinutes)))
		{
			return new(job.Name, "Stalled", "The running job has a missing or expired execution claim.");
		}
		if (!job.IsEnabled)
		{
			return job.AutoDisabled ? new(job.Name, "AutoDisabled", "The scheduler disabled this job. Check its configuration.") : null;
		}
		if (job.RunState == JobRunState.Idle && (job.NextRunUtc is null ||
			(now - job.NextRunUtc >= _grace && !(held && PublishingGate.AppliesTo(job)))))
		{
			return new(job.Name, "Overdue", job.NextRunUtc is null ? "No next run is scheduled."
				: $"The job was due at {job.NextRunUtc:yyyy-MM-dd HH:mm} UTC.");
		}
		if (job.ConsecutiveFailureCount >= 3)
		{
			return new(job.Name, "RepeatedFailures", $"{job.ConsecutiveFailureCount} consecutive runs had failures or incomplete deliveries.");
		}
		return null;
	}

	public async Task CheckAsync(CancellationToken ct)
	{
		foreach (var issue in await InspectAsync(ct))
		{
			var key = issue.JobName is null ? "scheduler:heartbeat" : $"job:{issue.JobName}";
			var report = new EmailReport("BarretApi — scheduler health alert",
				[new ReportSection(issue.JobName ?? "Scheduler", [issue.Message, "Check GET /api/monitoring/scheduler for current status."])]);
			await _email.SendReportAsync(key, _ => Task.FromResult(report), null, ct);
		}
	}
}
