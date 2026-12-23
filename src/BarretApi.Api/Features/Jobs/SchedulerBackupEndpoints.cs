using System.Text.Json.Serialization;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using FastEndpoints;

namespace BarretApi.Api.Features.Jobs;

public sealed record SchedulerBackupResponse(int Version, DateTimeOffset ExportedAtUtc, List<SaveJobRequest> Jobs,
	PublishingRules Rules, Dictionary<string, PublishingTemplate>? Templates = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class RestoreSchedulerRequest
{
	public SchedulerBackupResponse? Backup { get; init; }
	public bool DryRun { get; init; } = true;
	public bool OverwriteExisting { get; init; }
	public bool RestoreEnabled { get; init; }
	public bool RestoreTemplates { get; init; }
	public bool RestoreRules { get; init; }
}

public sealed record RestoreSchedulerResponse(bool DryRun, List<string> Create, List<string> Replace, List<string> Skip,
	List<string> Enabled, bool RestoreRules, bool RestoreTemplates);

public sealed class SchedulerBackupEndpoint(IScheduledJobRepository jobs, PublishingGate gate, TimeProvider clock)
	: EndpointWithoutRequest<SchedulerBackupResponse>
{
	private readonly IScheduledJobRepository _jobs = jobs;
	private readonly PublishingGate _gate = gate;
	private readonly TimeProvider _clock = clock;

	public override void Configure()
	{
		Get("/api/automation/backup");
		Summary(s => s.Summary = "Export recurring job definitions and publishing rules without execution state");
	}

	public override async Task HandleAsync(CancellationToken ct)
	{
		var jobs = await _jobs.GetAllAsync(ct);
		var state = await _gate.ReadAsync(ct);
		HttpContext.Response.Headers.CacheControl = "no-store";
		await Send.OkAsync(new SchedulerBackupResponse(1, _clock.GetUtcNow(), jobs.Select(ExportJob).ToList(), state.Rules, state.Templates), ct);
	}

	private static SaveJobRequest ExportJob(ScheduledJobRecord job)
	{
		return new()
		{
			TemplateName = job.TemplateName, Name = job.Name, DisplayName = job.DisplayName, JobType = job.JobType,
			CronExpression = job.CronExpression, TimeZoneId = job.TimeZoneId, ArgumentsJson = job.ArgumentsJson,
			IsEnabled = job.IsEnabled, MaxRetryCount = job.MaxRetryCount, RetryBaseDelaySeconds = job.RetryBaseDelaySeconds
		};
	}
}

public sealed class RestoreSchedulerEndpoint(IScheduledJobRepository jobs, JobHandlerRegistry handlers,
	PublishingGate gate, TimeProvider clock) : Endpoint<RestoreSchedulerRequest, RestoreSchedulerResponse>
{
	private readonly IScheduledJobRepository _jobs = jobs;
	private readonly JobHandlerRegistry _handlers = handlers;
	private readonly PublishingGate _gate = gate;
	private readonly TimeProvider _clock = clock;
	private readonly SaveJobValidator _validator = new();

	public override void Configure()
	{
		Post("/api/automation/restore");
		Summary(s => s.Summary = "Validate a scheduler backup or apply up to 100 definitions without deleting other jobs");
	}

	public override async Task HandleAsync(RestoreSchedulerRequest req, CancellationToken ct)
	{
		if (req.Backup is not { Version: 1, Jobs: { Count: <= 100 }, Rules: not null } backup ||
			backup.Jobs.Any(j => j is null) || backup.Rules.Validate() is not null ||
			(req.RestoreTemplates && !PublishingTemplate.ValidCatalog(backup.Templates)))
		{
			AddError("Supply a version 1 backup with valid rules and up to 100 job definitions.");
			await Send.ErrorsAsync(400, ct);
			return;
		}

		var existing = (await _jobs.GetAllAsync(ct)).ToDictionary(j => j.Name, StringComparer.OrdinalIgnoreCase);
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var plan = new RestoreSchedulerResponse(req.DryRun, [], [], [], [], req.RestoreRules, req.RestoreTemplates);
		var writes = new List<ScheduledJobRecord>();
		var now = _clock.GetUtcNow();
		foreach (var definition in backup.Jobs)
		{
			var validation = await _validator.ValidateAsync(definition, ct);
			if (!validation.IsValid || !seen.Add(definition.Name) || definition.ArgumentsJson?.Length > 32000 ||
				!JobRequestValidation.TryBuildSchedule(definition, _handlers, out var schedule, out _, out _, out _))
			{
				AddError($"Invalid or duplicate job definition at position {backup.Jobs.IndexOf(definition) + 1}. Check the name, arguments, type and schedule.");
				await Send.ErrorsAsync(400, ct);
				return;
			}
			var current = existing.GetValueOrDefault(definition.Name);
			if (current is not null && !req.OverwriteExisting)
			{
				plan.Skip.Add(definition.Name);
				continue;
			}
			if (current is not null && (current.RunState == JobRunState.Running || string.IsNullOrEmpty(current.ETag)))
			{
				AddError($"Cannot replace {definition.Name} while running or without a storage version.");
				await Send.ErrorsAsync(409, ct);
				return;
			}

			var enabled = req.RestoreEnabled ? definition.IsEnabled : current?.IsEnabled == true;
			var job = Build(definition, current, schedule, enabled, now);
			(current is null ? plan.Create : plan.Replace).Add(job.Name);
			if (enabled)
			{
				plan.Enabled.Add(job.Name);
			}
			writes.Add(job);
		}

		if (req.RestoreTemplates || writes.Any(j => j.TemplateName is not null))
		{
			var catalog = new Dictionary<string, PublishingTemplate>((await _gate.ReadAsync(ct)).Templates);
			if (req.RestoreTemplates)
			{
				foreach (var pair in backup.Templates!)
				{
					catalog[pair.Key] = pair.Value;
				}
			}
			if (!PublishingTemplate.ValidCatalog(catalog) || writes.Any(j => j.TemplateName is { } name && !catalog.ContainsKey(name)))
			{
				AddError("Restore the referenced templates or check the merged template catalog size.");
				await Send.ErrorsAsync(400, ct);
				return;
			}
		}

		if (!req.DryRun)
		{
			if (!await _jobs.TryRestoreAsync(writes, ct))
			{
				AddError("A job changed during restore. Review the latest backup and retry.");
				await Send.ErrorsAsync(409, ct);
				return;
			}
			if (req.RestoreTemplates)
			{
				await _gate.MergeTemplatesAsync(backup.Templates!, ct);
			}
			if (req.RestoreRules)
			{
				await _gate.SetRulesAsync(backup.Rules, ct);
			}
		}
		await Send.OkAsync(plan, ct);
	}

	private static ScheduledJobRecord Build(SaveJobRequest definition, ScheduledJobRecord? current,
		CronSchedule schedule, bool enabled, DateTimeOffset now)
	{
		var job = current ?? new ScheduledJobRecord
		{
			Name = definition.Name, DisplayName = definition.Name, JobType = definition.JobType,
			CronExpression = definition.CronExpression, CreatedAtUtc = now
		};
		var sameSchedule = job.CronExpression == definition.CronExpression && job.TimeZoneId == definition.TimeZoneId;
		job.NextRunUtc = !enabled ? null : sameSchedule && job.IsEnabled && job.NextRunUtc.HasValue
			? job.NextRunUtc : schedule.GetNextOccurrence(now);
		job.JobType = definition.JobType.Trim();
		job.DisplayName = string.IsNullOrWhiteSpace(definition.DisplayName) ? definition.Name : definition.DisplayName.Trim();
		job.CronExpression = definition.CronExpression.Trim();
		job.TimeZoneId = string.IsNullOrWhiteSpace(definition.TimeZoneId) ? "UTC" : definition.TimeZoneId.Trim();
		job.TemplateName = definition.TemplateName;
		job.ArgumentsJson = definition.ArgumentsJson;
		job.IsEnabled = enabled;
		job.AutoDisabled = false;
		job.MaxRetryCount = definition.MaxRetryCount;
		job.RetryBaseDelaySeconds = definition.RetryBaseDelaySeconds;
		job.UpdatedAtUtc = now;
		return job;
	}
}
