using System.Diagnostics;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BarretApi.Core.Services;

/// <summary>
/// Selects due jobs, claims them, runs their handlers, records the outcome, and
/// reschedules. Takes <see cref="TimeProvider"/> so schedule behaviour is testable
/// without waiting on the wall clock.
/// </summary>
public sealed class JobDispatcher(
    IScheduledJobRepository jobRepository,
    IJobRunRepository runRepository,
    JobHandlerRegistry handlerRegistry,
    IOptions<JobSchedulerOptions> options,
    TimeProvider timeProvider,
    ILogger<JobDispatcher> logger,
    IEmailNotificationService? emailNotificationService = null,
	PublishingGate? publishingGate = null)
{
    private readonly PublishingGate? _gate = publishingGate;
    private readonly IScheduledJobRepository _jobRepository = jobRepository;
    private readonly IJobRunRepository _runRepository = runRepository;
    private readonly JobHandlerRegistry _handlerRegistry = handlerRegistry;
    private readonly JobSchedulerOptions _options = options.Value;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<JobDispatcher> _logger = logger;
    private readonly IEmailNotificationService? _emailNotificationService = emailNotificationService;

    /// <summary>
    /// Runs every job that is due. Returns how many were executed.
    /// </summary>
    public async Task<int> RunDueJobsAsync(CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var dueJobs = await _jobRepository.GetDueAsync(now, cancellationToken);
        var executedCount = 0;
		var publishingHeld = false;

        foreach (var job in dueJobs)
        {
            cancellationToken.ThrowIfCancellationRequested();

			// Once a hold is observed, defer remaining publishers until the next tick.
			// Leave each occurrence due so oldest-first ordering survives a restart.
			if (_gate is not null && PublishingGate.AppliesTo(job))
			{
				publishingHeld = publishingHeld ||
					(await _gate.ReadAsync(cancellationToken)).HoldReason(_timeProvider.GetUtcNow()) is not null;
				if (publishingHeld)
				{
					continue;
				}
			}

            if (job.RunState == JobRunState.Running && !IsClaimStale(job, now))
            {
                _logger.LogInformation(
                    "Skipping job {JobName}: a run claimed at {ClaimedAt} is still in progress.",
                    job.Name,
                    job.ClaimedAtUtc);
                continue;
            }

            if (job.RunState == JobRunState.Running)
            {
                _logger.LogWarning(
                    "Reclaiming job {JobName}: its claim from {ClaimedAt} is older than the {TimeoutMinutes} minute timeout.",
                    job.Name,
                    job.ClaimedAtUtc,
                    _options.ClaimTimeoutMinutes);
            }

            var scheduledForUtc = job.NextRunUtc;

            if (!await _jobRepository.TryClaimAsync(job, _timeProvider.GetUtcNow(), cancellationToken))
            {
                _logger.LogInformation("Skipping job {JobName}: the claim was taken by another writer.", job.Name);
                continue;
            }

            executedCount++;
            await ExecuteClaimedJobAsync(job, JobTriggerType.Scheduled, scheduledForUtc, cancellationToken);
        }

        return executedCount;
    }

    /// <summary>
    /// Runs a job out of band. Does not change the job's next run time, and works on a
    /// disabled job. Returns <see cref="ManualRunOutcome.Busy"/> rather than starting a
    /// second concurrent execution.
    /// </summary>
    public async Task<ManualRunResult> RunManuallyAsync(
        string jobName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobName);

        var job = await _jobRepository.GetByNameAsync(jobName, cancellationToken);
        if (job is null)
        {
            return new ManualRunResult(ManualRunOutcome.NotFound, null);
        }

        var now = _timeProvider.GetUtcNow();
        if (job.RunState == JobRunState.Running && !IsClaimStale(job, now))
        {
            return new ManualRunResult(ManualRunOutcome.Busy, null);
        }

        if (!await _jobRepository.TryClaimAsync(job, now, cancellationToken))
        {
            return new ManualRunResult(ManualRunOutcome.Busy, null);
        }

        var run = await ExecuteClaimedJobAsync(job, JobTriggerType.Manual, null, cancellationToken);
        return new ManualRunResult(ManualRunOutcome.Completed, run);
    }

    private async Task<JobRunRecord> ExecuteClaimedJobAsync(
        ScheduledJobRecord job,
        JobTriggerType triggerType,
        DateTimeOffset? scheduledForUtc,
        CancellationToken cancellationToken)
    {
        var startedAt = _timeProvider.GetUtcNow();
        var runId = $"run-{startedAt:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var stopwatch = Stopwatch.StartNew();

        var run = new JobRunRecord
        {
            RunId = runId,
            JobName = job.Name,
            JobType = job.JobType,
            TriggerType = triggerType,
            ScheduledForUtc = scheduledForUtc,
            StartedAtUtc = startedAt,
            Status = JobRunStatus.Succeeded,
            AttemptCount = 0
        };

        var fatalConfigurationError = ValidateJobConfiguration(job);
        if (fatalConfigurationError is not null)
        {
            stopwatch.Stop();

            if (triggerType == JobTriggerType.Scheduled)
            {
                job.IsEnabled = false;
                job.AutoDisabled = true;
                _logger.LogError(
                    "Job {JobName} has been disabled because it is misconfigured: {Error}",
                    job.Name,
                    fatalConfigurationError);
            }
            else
            {
                _logger.LogError(
                    "Job {JobName} is misconfigured: {Error}",
                    job.Name,
                    fatalConfigurationError);
            }

            await CompleteRunAsync(job, run, JobRunStatus.Failed, null, fatalConfigurationError, stopwatch, cancellationToken);
            await NotifyFailureAsync(job, run, cancellationToken);
            return run;
        }

        var context = new JobExecutionContext(
            job.Name,
            job.JobType,
            runId,
            scheduledForUtc,
			job.ArgumentsJson)
		{
			JobCreatedAtUtc = job.CreatedAtUtc,
			TimeZoneId = string.IsNullOrWhiteSpace(job.TimeZoneId) ? "UTC" : job.TimeZoneId.Trim()
		};

        var handler = _handlerRegistry.Resolve(job.JobType);

        var maxAttempts = Math.Max(0, job.MaxRetryCount) + 1;
        JobExecutionResult? result = null;
        AutomatedPostFailures? failures = null;
		var morePending = false;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            run.AttemptCount = attempt;

            using var postingScope = new PostingJobScope(run, maxAttempts,
                (number, ct) => DelayBeforeRetryAsync(job, number, ct),
                ct => ReservePublicationAsync(job, triggerType, ct),
				triggerType == JobTriggerType.Scheduled ? _gate : null);
            try
            {
				if (job.TemplateName is { } templateName)
				{
					var state = await _gate!.ReadAsync(cancellationToken);
					if (!state.Templates.TryGetValue(templateName, out var template))
					{
						result = JobExecutionResult.Fail($"Publishing template '{templateName}' was not found.");
						break;
					}
					postingScope.Template = template;
				}
                result = await handler.ExecuteAsync(context, cancellationToken);
            }
			catch (PublishingHeldException)
			{
				// The rules changed while the handler was preparing content.
				await _jobRepository.ReleaseClaimAsync(job, CancellationToken.None);
				run.Status = JobRunStatus.Aborted;
				run.Summary = "Publishing deferred. The occurrence remains due.";
				run.CompletedAtUtc = _timeProvider.GetUtcNow();
				run.DurationMs = stopwatch.ElapsedMilliseconds;
				await _runRepository.AddAsync(run, CancellationToken.None);
				return run;
			}
            catch (PublicationClaimLostException)
            {
                // Another worker owns the job. Do not overwrite its claim or schedule.
                run.Status = JobRunStatus.Aborted;
                run.ErrorMessage = "Job claim lost before publishing.";
                run.CompletedAtUtc = _timeProvider.GetUtcNow();
                run.DurationMs = stopwatch.ElapsedMilliseconds;
                await _runRepository.AddAsync(run, CancellationToken.None);
                return run;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return await AbortRunAsync(job, run, stopwatch, "during execution", cancellationToken: CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Job {JobName} threw on attempt {Attempt}.", job.Name, attempt);
                result = JobExecutionResult.Fail(ex.Message);
            }

            // Once publishing starts, only the delivery loop may retry. Re-entering
            // the handler could select new content or repeat successful deliveries.
            if (result.Success || postingScope.PublishingStarted)
            {
				morePending = postingScope.MorePending;
                failures = postingScope.Failures;
                break;
            }

            if (attempt < maxAttempts)
            {
                try
                {
                    await DelayBeforeRetryAsync(job, attempt, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return await AbortRunAsync(job, run, stopwatch, "while waiting to retry", cancellationToken: CancellationToken.None);
                }
            }
        }

        stopwatch.Stop();

		var previousFailures = job.ConsecutiveFailureCount;
		var previouslyFailed = previousFailures > 0 && job.LastRunStatus is JobRunStatus.Failed or JobRunStatus.Succeeded;
        var status = result!.Success ? JobRunStatus.Succeeded : JobRunStatus.Failed;
        try
        {
            await CompleteRunAsync(
                job,
                run,
                status,
                result.Summary,
                result.ErrorMessage,
                stopwatch,
                cancellationToken,
				isPartialSuccess: result.IsPartialSuccess || failures?.Any == true,
				morePending: morePending);
        }
        finally
        {
            // A job-history outage must not hide known delivery failures.
            if (!cancellationToken.IsCancellationRequested && (status == JobRunStatus.Failed || failures?.Any == true))
            {
                await NotifyFailureAsync(job, run, cancellationToken, failures);
            }
        }

		if (previouslyFailed && job.ConsecutiveFailureCount == 0 && !cancellationToken.IsCancellationRequested)
		{
			await NotifyRecoveryAsync(job, run, previousFailures, cancellationToken);
		}

        return run;
    }

	private async Task NotifyRecoveryAsync(ScheduledJobRecord job, JobRunRecord run, int previousFailures, CancellationToken ct)
	{
		if (_emailNotificationService is null)
		{
			return;
		}

		var report = new EmailReport($"BarretApi — job recovered — {job.Name}",
			[new ReportSection(job.DisplayName, [
				$"The {run.TriggerType.ToString().ToLowerInvariant()} run completed successfully at {run.CompletedAtUtc:yyyy-MM-dd HH:mm} UTC.",
				$"Previous consecutive unsuccessful runs · {previousFailures}",
				$"Run ID · {run.RunId}",
				"This confirms the latest run succeeded. Check posting history for older deliveries that may still need attention."
			])]);
		try
		{
			await _emailNotificationService.SendReportAsync($"recovery:{job.Name}", _ => Task.FromResult(report), null, ct);
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Failed to send a recovery notification for job {JobName}.", job.Name);
		}
	}

    private sealed class PublicationClaimLostException : Exception;

    private async Task ReservePublicationAsync(ScheduledJobRecord job, JobTriggerType trigger, CancellationToken ct)
    {
        if (trigger != JobTriggerType.Scheduled)
        {
            return;
        }

        // Consume this occurrence under the claim's ETag before a provider can
        // accept a post. A restart during backoff must not replay the same slot.
        var now = _timeProvider.GetUtcNow();
        var previous = job.NextRunUtc;
        job.NextRunUtc = ComputeNextRun(job, now);
        try
        {
            if (!await _jobRepository.TryClaimAsync(job, now, ct))
            {
                throw new PublicationClaimLostException();
            }
        }
        catch
        {
            job.NextRunUtc = previous;
            throw;
        }
    }

    /// <summary>
    /// A claim older than the configured timeout is assumed to belong to a process that
    /// died mid-run. A running job with no claim timestamp is stale by definition.
    /// </summary>
    private bool IsClaimStale(ScheduledJobRecord job, DateTimeOffset nowUtc)
    {
        if (job.ClaimedAtUtc is null)
        {
            return true;
        }

        return nowUtc - job.ClaimedAtUtc.Value >= TimeSpan.FromMinutes(_options.ClaimTimeoutMinutes);
    }

    /// <summary>
    /// Returns a message when the job cannot be run at all — an unknown handler or an
    /// unparseable schedule. Both disable the job rather than looping on every tick.
    /// </summary>
    private string? ValidateJobConfiguration(ScheduledJobRecord job)
    {
        if (!_handlerRegistry.IsRegistered(job.JobType))
        {
            return $"No job handler is registered for job type '{job.JobType}'.";
        }

        if (!CronSchedule.TryParse(job.CronExpression, job.TimeZoneId, out _, out var cronError))
        {
            return cronError;
        }

        return null;
    }

    /// <summary>
    /// Records a genuine-shutdown abort and releases the claim. Called whether cancellation
    /// happens while the handler is running or while waiting out the retry backoff — either
    /// way nothing further should be attempted, and the run must still be written so the
    /// claim does not wedge until the timeout.
    /// </summary>
    private async Task<JobRunRecord> AbortRunAsync(
        ScheduledJobRecord job,
        JobRunRecord run,
        Stopwatch stopwatch,
        string reason,
        CancellationToken cancellationToken)
    {
        stopwatch.Stop();
        _logger.LogWarning("Job {JobName} was cancelled {Reason}.", job.Name, reason);
        await CompleteRunAsync(
            job,
            run,
            JobRunStatus.Aborted,
            null,
            "Execution was cancelled before it completed.",
            stopwatch,
            cancellationToken);
        return run;
    }

    private async Task CompleteRunAsync(
        ScheduledJobRecord job,
        JobRunRecord run,
        JobRunStatus status,
        string? summary,
        string? errorMessage,
        Stopwatch stopwatch,
        CancellationToken cancellationToken,
        bool isPartialSuccess = false,
		bool morePending = false)
    {
        var completedAt = _timeProvider.GetUtcNow();

        run.Status = status;
        run.Summary = morePending ? $"{summary} More feed entries pending." : summary;
        run.ErrorMessage = errorMessage;
        run.CompletedAtUtc = completedAt;
        run.DurationMs = stopwatch.ElapsedMilliseconds;

        job.RunState = JobRunState.Idle;
        job.ClaimedAtUtc = null;
        job.LastRunUtc = completedAt;
        job.LastRunStatus = status;
        job.LastRunError = errorMessage;
        job.LastRunDurationMs = run.DurationMs;
        job.UpdatedAtUtc = completedAt;

        // A platform still failing after retries must remain visible in the failure count.
        if (status == JobRunStatus.Succeeded && !isPartialSuccess)
        {
            job.ConsecutiveFailureCount = 0;
        }
        else
        {
            job.ConsecutiveFailureCount++;
        }

        if (run.TriggerType == JobTriggerType.Scheduled && status != JobRunStatus.Aborted)
        {
            job.NextRunUtc = morePending ? completedAt : ComputeNextRun(job, completedAt);
        }

        await _runRepository.AddAsync(run, cancellationToken);
        await _jobRepository.UpdateAsync(job, cancellationToken);
    }

    /// <summary>
    /// Exponential backoff between attempts. A base delay of zero disables waiting,
    /// which is what keeps the dispatcher tests fast.
    /// </summary>
    private async Task DelayBeforeRetryAsync(
        ScheduledJobRecord job,
        int attempt,
        CancellationToken cancellationToken)
    {
        if (job.RetryBaseDelaySeconds <= 0)
        {
            return;
        }

        var seconds = job.RetryBaseDelaySeconds * Math.Pow(2, attempt - 1);
        var delay = TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.FromMinutes(15).TotalSeconds));

        _logger.LogInformation(
            "Waiting {DelaySeconds}s before the next attempt for job {JobName} after attempt {Attempt}.",
            delay.TotalSeconds,
            job.Name,
            attempt);

        await Task.Delay(delay, _timeProvider, cancellationToken);
    }

    /// <summary>
    /// Send one summary for the run, including any unresolved platform deliveries.
    /// </summary>
    private async Task NotifyFailureAsync(
        ScheduledJobRecord job,
        JobRunRecord run,
        CancellationToken cancellationToken,
        AutomatedPostFailures? failures = null)
    {
        if (_emailNotificationService is null)
        {
            return;
        }

        var context = new Dictionary<string, string>
        {
            ["JobName"] = job.Name,
            ["JobType"] = job.JobType,
            ["RunId"] = run.RunId,
            ["Attempts"] = run.AttemptCount.ToString(),
            ["ConsecutiveFailures"] = job.ConsecutiveFailureCount.ToString(),
            ["NextRunUtc"] = job.NextRunUtc?.ToString("O") ?? "none"
        };

        try
        {
            await _emailNotificationService.SendPostFailureNotificationAsync(
                $"job:{job.Name}",
                failures?.Any == true ? failures.BuildEmail()
                    : new FailureEmailDetails(run.ErrorMessage ?? "The job failed without reporting an error message."),
                context,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send a failure notification for job {JobName}.", job.Name);
        }
    }

    /// <summary>
    /// The next occurrence after <paramref name="fromUtc"/> — deliberately not after the
    /// slot that was missed, so any number of missed occurrences collapse into one catch-up run.
    /// </summary>
    private static DateTimeOffset? ComputeNextRun(ScheduledJobRecord job, DateTimeOffset fromUtc)
    {
        return CronSchedule.TryParse(job.CronExpression, job.TimeZoneId, out var schedule, out _)
            ? schedule!.GetNextOccurrence(fromUtc)
            : null;
    }
}
