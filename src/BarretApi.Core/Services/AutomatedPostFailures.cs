using System.Text;
using System.Text.Json;
using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

// A single publication can have final failures in several history entries.
// Keep only the final outcome of each platform, never provider messages or media.
internal sealed class AutomatedPostFailures
{
	private enum Action { Retry, Verify, PublishedEvidence, Unavailable }
	private sealed record Failure(string Platform, string Code, Action Next);
	private sealed record Batch(string Source, int Attempt, string? HistoryId, string? PublicationId, List<Failure> Failures);
	private readonly List<Batch> _batches = [];

	public bool Any => _batches.Count > 0;

	public void RecordBatch(string source, int attempt, IReadOnlyList<PlatformPostResult> results,
		IReadOnlyList<string> retrying, PostHistoryDetails? entry)
	{
		var failures = results.Where(r => !r.Success && !retrying.Contains(r.Platform, StringComparer.OrdinalIgnoreCase))
			.Select(r => FailureFor(r, entry)).ToList();
		if (failures.Count > 0)
		{
			_batches.Add(new Batch(source, attempt, entry?.Id, entry?.Job?.PublicationId, failures));
		}
	}

	private static Failure FailureFor(PlatformPostResult result, PostHistoryDetails? entry)
	{
		// Unconfigured names can come straight from unvalidated job arguments.
		var platform = result.Platform.ToLowerInvariant();
		if (platform is not ("bluesky" or "mastodon" or "linkedin"))
		{
			return new Failure("Unrecognized platform", SafeCode(result.ErrorCode), Action.Unavailable);
		}
		return new Failure(platform, SafeCode(result.ErrorCode), NextAction(platform, entry));
	}

	private static string SafeCode(string? code)
	{
		return code is "AUTH_FAILED" or "VALIDATION_FAILED" or "RATE_LIMITED" or "IMAGE_DOWNLOAD_FAILED"
			or "IMAGE_UPLOAD_FAILED" or "PLATFORM_NOT_CONFIGURED" or "CONFIGURATION_FAILED"
			or "THREAD_BROKEN" or "PLATFORM_ERROR" ? code : "UNKNOWN_ERROR";
	}

	private static Action NextAction(string platform, PostHistoryDetails? entry)
	{
		var delivery = entry?.Results.FirstOrDefault(r => string.Equals(r.Platform, platform, StringComparison.OrdinalIgnoreCase));
		if (delivery is null)
		{
			return Action.Unavailable;
		}
		if (HistoryRetryPolicy.HasReceipt(delivery))
		{
			return Action.PublishedEvidence;
		}
		if (entry?.RetryablePlatforms?.Contains(platform, StringComparer.OrdinalIgnoreCase) != true)
		{
			return Action.Unavailable;
		}
		return HistoryRetryPolicy.RequiresConfirmation(delivery) ? Action.Verify : Action.Retry;
	}

	public string BuildEmail()
	{
		var body = new StringBuilder();
		body.AppendLine("Some automated deliveries failed. No more retries are scheduled for this run.");
		body.AppendLine("Check the latest history and fix the reported issue first. Rerunning the job can duplicate successful posts.");
		body.AppendLine("Use your X-Api-Key header for each request and Content-Type application/json for POST.");
		body.AppendLine("If a retry fails, use the new history ID returned in post.id for the next attempt.");
		foreach (var batch in _batches)
		{
			body.AppendLine();
			body.AppendLine($"{batch.Source} (attempt {batch.Attempt})");
			if (batch.PublicationId is not null)
			{
				body.AppendLine($"Publication ID: {batch.PublicationId}");
			}
			foreach (var failure in batch.Failures)
			{
				body.AppendLine($"- {failure.Platform} ({failure.Code}){Guidance(failure.Next)}");
			}
			if (batch.HistoryId is null)
			{
				body.AppendLine("Posting history ID unavailable. Check the job logs and provider accounts before taking action.");
				continue;
			}

			var path = $"/api/social-posts/history/{batch.HistoryId}";
			body.AppendLine($"Posting history ID: {batch.HistoryId}");
			body.AppendLine($"GET {path}");
			AppendRetry(body, path, batch.Failures, Action.Retry);
			AppendRetry(body, path, batch.Failures, Action.Verify);
		}
		return body.ToString();
	}

	private static string Guidance(Action next)
	{
		return next switch
		{
			Action.PublishedEvidence => " A post or thread segment may already be live. Check the provider and complete manually. Do not replay.",
			Action.Unavailable => " No history retry is available. Review the provider and logs.",
			_ => string.Empty
		};
	}

	private static void AppendRetry(StringBuilder body, string path, List<Failure> failures, Action action)
	{
		var platforms = failures.Where(f => f.Next == action).Select(f => f.Platform).ToArray();
		if (platforms.Length == 0)
		{
			return;
		}
		var verify = action == Action.Verify;
		body.AppendLine(verify
			? "Uncertain delivery. Only send this request after verifying the post is absent on every listed platform."
			: "Retry these failed platforms using the original content.");
		body.AppendLine($"POST {path}/retry");
		body.AppendLine(verify
			? JsonSerializer.Serialize(new { platforms, confirmNotPublished = true })
			: JsonSerializer.Serialize(new { platforms }));
	}
}
