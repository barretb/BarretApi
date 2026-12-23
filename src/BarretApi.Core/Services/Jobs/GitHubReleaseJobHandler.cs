using System.Text.Json;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;

namespace BarretApi.Core.Services.Jobs;

public sealed class GitHubReleaseJobHandler(GitHubReleaseService service) : IScheduledJobHandler
{
	private readonly GitHubReleaseService _service = service;

	public string JobType => GitHubReleaseCommand.Source;

	public static string? ValidateArguments(string? json)
	{
		try
		{
			var command = JobArguments.Deserialize<GitHubReleaseCommand>(json) ?? new();
			return command.Validate(scheduled: true);
		}
		catch (JsonException)
		{
			return "Invalid GitHub release arguments. Check the JSON field types.";
		}
	}

	public async Task<JobExecutionResult> ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken = default)
	{
		if (ValidateArguments(context.ArgumentsJson) is { } error)
		{
			return JobExecutionResult.Fail(error);
		}
		if (context.JobCreatedAtUtc is not { } created || created == default)
		{
			return JobExecutionResult.Fail("Cannot monitor releases without the job creation time.");
		}

		var command = JobArguments.Deserialize<GitHubReleaseCommand>(context.ArgumentsJson)!;
		var result = await _service.AnnounceAsync(command, created, cancellationToken);
		var subject = $"{command.Repository} {result.Release?.Tag}";
		return result.Status switch
		{
			"NoRelease" or "AlreadyClaimed" => JobExecutionResult.Ok($"No new releases for {command.Repository}."),
			"PlatformUnavailable" => JobExecutionResult.Fail("A requested platform is unavailable. Nothing was published."),
			"Preview" => result.Results is { Count: > 0 } && result.Results.All(r => r.Success)
				? JobExecutionResult.Ok($"Previewed {subject}. Nothing was published.")
				: JobExecutionResult.Fail($"Could not preview {subject}."),
			_ => PlatformResultSummary.ToResult(result.Results!, subject)
		};
	}
}
