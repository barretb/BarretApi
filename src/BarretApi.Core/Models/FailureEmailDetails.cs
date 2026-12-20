using System.Text;
using System.Text.Json;

namespace BarretApi.Core.Models;

public enum FailureAction { Unavailable, PublishedEvidence, Retry, Verify }

public sealed record PlatformFailure(string Platform, string Code, FailureAction Next);

public sealed record FailureBatch(string Source, int Attempt, string? HistoryId, string? PublicationId,
	IReadOnlyList<PlatformFailure> Failures)
{
	public string? HistoryPath => HistoryId is null ? null : $"/api/social-posts/history/{HistoryId}";

	public IEnumerable<FailureGroup> Groups => Failures.GroupBy(f => f.Next)
		.Select(group => new FailureGroup(group.Key, group.ToArray()));
}

public sealed record FailureGroup(FailureAction Action, IReadOnlyList<PlatformFailure> Failures)
{
	public string Guidance => Action switch
	{
		FailureAction.Retry => "Fix the reported issue, then retry these platforms using the original content.",
		FailureAction.Verify => "Only send this request after verifying the post is absent on every listed platform.",
		FailureAction.PublishedEvidence => "A post or thread segment may already be live. Check the provider and complete manually. Do not replay.",
		_ => "No history retry is available. Review the provider and logs."
	};

	public string? RetryBody()
	{
		var platforms = Failures.Select(f => f.Platform).ToArray();
		return Action switch
		{
			FailureAction.Retry => JsonSerializer.Serialize(new { platforms }),
			FailureAction.Verify => JsonSerializer.Serialize(new { platforms, confirmNotPublished = true }),
			_ => null
		};
	}
}

public sealed record FailureEmailDetails(string Message)
{
	public const string MissingHistory = "Posting history ID unavailable. Check the job logs and provider accounts before taking action.";
	public const string CheckHistory = "Check the latest history first. Repeating the entire post can duplicate successful deliveries.";
	public const string Headers = "Use your X-Api-Key header for each request.";
	public const string JsonHeader = "For POST, set Content-Type to application/json and send the JSON shown below the path.";
	public const string FollowUp = "If a retry fails, use the new history ID returned in post.id for the next attempt.";

	public IReadOnlyList<FailureBatch> Batches { get; init; } = [];
	public string? TestNotice { get; init; }
	public bool HasHistory => Batches.Any(b => b.HistoryPath is not null);
	public bool CanRetry => Batches.Any(b => b.HistoryPath is not null
		&& b.Failures.Any(f => f.Next is FailureAction.Retry or FailureAction.Verify));

	public string ToPlainText()
	{
		if (Batches.Count == 0)
		{
			return Message;
		}

		var body = new StringBuilder();
		if (TestNotice is not null)
		{
			body.AppendLine(TestNotice).AppendLine();
		}
		body.AppendLine(Message);
		if (HasHistory)
		{
			body.AppendLine(CheckHistory).AppendLine(Headers);
		}
		if (CanRetry)
		{
			body.AppendLine(JsonHeader).AppendLine(FollowUp);
		}
		foreach (var batch in Batches)
		{
			AppendBatch(body, batch);
		}
		return body.ToString();
	}

	private static void AppendBatch(StringBuilder body, FailureBatch batch)
	{
		body.AppendLine().AppendLine($"{batch.Source} (attempt {batch.Attempt})");
		if (batch.PublicationId is not null)
		{
			body.AppendLine($"Publication ID: {batch.PublicationId}");
		}
		if (batch.HistoryPath is null)
		{
			body.AppendLine(MissingHistory);
		}
		else
		{
			body.AppendLine($"Posting history ID: {batch.HistoryId}");
			body.AppendLine($"GET {batch.HistoryPath}");
		}
		foreach (var group in batch.Groups)
		{
			foreach (var failure in group.Failures)
			{
				body.AppendLine($"- {failure.Platform} ({failure.Code})");
			}
			body.AppendLine(group.Guidance);
			if (batch.HistoryPath is not null && group.RetryBody() is { } json)
			{
				body.AppendLine($"POST {batch.HistoryPath}/retry").AppendLine(json);
			}
		}
	}
}
