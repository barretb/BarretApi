using System.Text.Json;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;

namespace BarretApi.Core.Services.Jobs;

public sealed class OnThisDayJobHandler(OnThisDayService service) : IScheduledJobHandler
{
	private readonly OnThisDayService _service = service;
	public string JobType => OnThisDayCommand.Source;

	public static string? ValidateArguments(string? json)
	{
		return Parse(json, out _);
	}

	private static string? Parse(string? json, out OnThisDayCommand command)
	{
		command = new();
		try
		{
			command = JobArguments.Deserialize<OnThisDayCommand>(json) ?? new();
			return command.Validate();
		}
		catch (JsonException)
		{
			return "Invalid On This Day arguments. Use feedUrl, filter, platforms, excludeTags, cooldownDays and dryRun.";
		}
	}

	public async Task<JobExecutionResult> ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken = default)
	{
		if (Parse(context.ArgumentsJson, out var command) is { } error)
		{
			return JobExecutionResult.Fail(error);
		}
		var zone = TimeZoneInfo.FindSystemTimeZoneById(context.TimeZoneId);
		var result = await _service.RunAsync(command, zone, null, cancellationToken);
		return result.Status switch
		{
			"NoMatch" => JobExecutionResult.Ok($"No eligible article for {result.Date:MMMM d} in a previous year."),
			"Cooldown" => JobExecutionResult.Ok("Skipped because all matching articles were recently promoted."),
			"PlatformUnavailable" => JobExecutionResult.Fail("A requested platform is unavailable. Nothing was published."),
			"Preview" => JobExecutionResult.Ok($"Previewed {result.Post!.SelectedEntry.Title}. Nothing was posted."),
			_ when command.DryRun => JobExecutionResult.Fail("On This Day preview failed. Nothing was posted."),
			_ => PlatformResultSummary.ToResult(result.Post!.PlatformResults, result.Post.SelectedEntry.Title)
		};
	}
}
