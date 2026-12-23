using System.Text.Json;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;

namespace BarretApi.Core.Services.Jobs;

public sealed class SourcePostJobHandler(string jobType, SourcePostService service) : IScheduledJobHandler
{
	private readonly SourcePostService _service = service;
	public string JobType { get; } = jobType;

	public static string? ValidateArguments(string source, string? json)
	{
		try
		{
			return (JobArguments.Deserialize<SourcePostCommand>(json) ?? new()).Validate(source);
		}
		catch (JsonException)
		{
			return "Check the field names and types in the publication arguments.";
		}
	}

	public async Task<JobExecutionResult> ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken = default)
	{
		if (ValidateArguments(JobType, context.ArgumentsJson) is { } error)
		{
			return JobExecutionResult.Fail(error);
		}
		var command = JobArguments.Deserialize<SourcePostCommand>(context.ArgumentsJson) ?? new();
		var result = await _service.RunAsync(JobType, command, null, cancellationToken);
		return result.Status switch
		{
			"NoActivity" or "AlreadyClaimed" or "DuplicateUrl" => JobExecutionResult.Ok($"Skipped {JobType} ({result.Status})."),
			"Preview" => JobExecutionResult.Ok($"Previewed {JobType} without publishing."),
			"PlatformUnavailable" or "PreviewFailed" or "PreviewChanged" => JobExecutionResult.Fail($"{JobType} failed ({result.Status})."),
			_ => PlatformResultSummary.ToResult(result.Results!, JobType)
		};
	}
}
