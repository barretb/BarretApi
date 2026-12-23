using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services.Jobs;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BarretApi.Core.Services;

public sealed class TipInventoryMonitor(IScheduledJobRepository jobs, ITipOfDayRepository tips,
	IOptions<TipOfDayOptions> options, IEmailNotificationService email, TimeProvider clock, ILogger<TipInventoryMonitor> logger)
{
	private readonly IScheduledJobRepository _jobs = jobs;
	private readonly ITipOfDayRepository _tips = tips;
	private readonly TipOfDayOptions _options = options.Value;
	private readonly IEmailNotificationService _email = email;
	private readonly TimeProvider _clock = clock;
	private readonly ILogger<TipInventoryMonitor> _logger = logger;

	public async Task CheckAsync(CancellationToken ct)
	{
		if (_options.InventoryWarningThreshold < 0)
		{
			return;
		}

		var jobs = await _jobs.GetAllAsync(ct);
		var categories = jobs.Where(j => j.IsEnabled && j.JobType.Equals("tip-of-day", StringComparison.OrdinalIgnoreCase))
			.Select(ReadCategory).OfType<string>().Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
		foreach (var category in categories)
		{
			await CheckCategoryAsync(category, ct);
		}
	}

	private string? ReadCategory(ScheduledJobRecord job)
	{
		try
		{
			return JobArguments.Deserialize<TipOfDayJobHandler.Arguments>(job.ArgumentsJson)?.Category?.Trim();
		}
		catch (JsonException)
		{
			_logger.LogWarning("Skipping tip inventory check for invalid arguments on job {JobName}", job.Name);
			return null;
		}
	}

	private async Task CheckCategoryAsync(string category, CancellationToken ct)
	{
		var now = _clock.GetUtcNow();
		var tips = await _tips.GetEligibleByCategoryAsync(category, now.AddDays(-_options.RepostCooldownDays), ct);
		if (tips.Count > _options.InventoryWarningThreshold)
		{
			return;
		}

		// Category names may contain characters that Azure Table row keys cannot store.
		var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(category.ToUpperInvariant())));
		var report = new EmailReport(tips.Count == 0 ? "BarretApi — no eligible tips" : "BarretApi — low tip inventory",
			[new ReportSection(category, [
				$"Eligible tips remaining · {tips.Count}",
				$"Previously published tips become eligible again after {_options.RepostCooldownDays} days.",
				"Add more tips to this category with POST /api/social-posts/tips."
			])]);
		await _email.SendReportAsync($"tip-inventory:{id}", _ => Task.FromResult(report), now.AddDays(1), ct);
	}
}
