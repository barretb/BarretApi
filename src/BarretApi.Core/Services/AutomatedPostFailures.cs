using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

// A single publication can have final failures in several history entries.
// Keep only the final outcome of each platform, never provider messages or media.
internal sealed class AutomatedPostFailures
{
	private readonly List<FailureBatch> _batches = [];

	public bool Any => _batches.Count > 0;

	public void RecordBatch(string source, int attempt, IReadOnlyList<PlatformPostResult> results,
		IReadOnlyList<string> retrying, PostHistoryDetails? entry)
	{
		var failures = results.Where(r => !r.Success && !retrying.Contains(r.Platform, StringComparer.OrdinalIgnoreCase))
			.Select(r => FailureFor(r, entry)).ToList();
		if (failures.Count > 0)
		{
			_batches.Add(new FailureBatch(source, attempt, entry?.Id, entry?.Job?.PublicationId, failures));
		}
	}

	private static PlatformFailure FailureFor(PlatformPostResult result, PostHistoryDetails? entry)
	{
		// Unconfigured names can come straight from unvalidated job arguments.
		var platform = result.Platform.ToLowerInvariant();
		if (platform is not ("bluesky" or "mastodon" or "linkedin"))
		{
			return new PlatformFailure("Unrecognized platform", SafeCode(result.ErrorCode), FailureAction.Unavailable);
		}
		return new PlatformFailure(platform, SafeCode(result.ErrorCode), NextAction(platform, entry));
	}

	private static string SafeCode(string? code)
	{
		return code is "AUTH_FAILED" or "VALIDATION_FAILED" or "RATE_LIMITED" or "IMAGE_DOWNLOAD_FAILED"
			or "IMAGE_UPLOAD_FAILED" or "PLATFORM_NOT_CONFIGURED" or "CONFIGURATION_FAILED"
			or "THREAD_BROKEN" or "PLATFORM_ERROR" ? code : "UNKNOWN_ERROR";
	}

	private static FailureAction NextAction(string platform, PostHistoryDetails? entry)
	{
		var delivery = entry?.Results.FirstOrDefault(r => string.Equals(r.Platform, platform, StringComparison.OrdinalIgnoreCase));
		if (delivery is null)
		{
			return FailureAction.Unavailable;
		}
		if (HistoryRetryPolicy.HasReceipt(delivery))
		{
			return FailureAction.PublishedEvidence;
		}
		if (entry?.RetryablePlatforms?.Contains(platform, StringComparer.OrdinalIgnoreCase) != true)
		{
			return FailureAction.Unavailable;
		}
		return HistoryRetryPolicy.RequiresConfirmation(delivery) ? FailureAction.Verify : FailureAction.Retry;
	}

	public FailureEmailDetails BuildEmail(string message = "Some automated deliveries failed. No more retries are scheduled for this run.")
	{
		return new FailureEmailDetails(message)
		{
			Batches = _batches.ToArray()
		};
	}
}
