using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

internal static class HistoryRetryPolicy
{
	public static bool HasReceipt(PostDeliveryDetails result)
	{
		return result.Success || result.PostId is not null || result.PostUrl is not null
			|| result.Segments?.Any(HasReceipt) == true;
	}

	public static bool RequiresConfirmation(PostDeliveryDetails result)
	{
		if (result.Segments is { Count: > 0 } segments)
		{
			return segments.All(s => s.ErrorCode == "THREAD_BROKEN")
				|| segments.Any(s => s.ErrorCode != "THREAD_BROKEN" && RequiresConfirmation(s));
		}

		return result.ErrorCode is not ("AUTH_FAILED" or "VALIDATION_FAILED" or "RATE_LIMITED"
			or "IMAGE_UPLOAD_FAILED" or "PLATFORM_NOT_CONFIGURED" or "CONFIGURATION_FAILED" or "NOT_ATTEMPTED");
	}

	public static IReadOnlyList<string> Available(PostHistoryDetails post)
	{
		if (post.RetryablePlatforms is { } available)
		{
			return available;
		}

		// Legacy queue entries still have the original record and live receipts.
		// Older job history cannot establish whether another round already recovered.
		if (post.Kind != "Scheduled" && !IsLegacyText(post))
		{
			return [];
		}
		return post.Results.Where(r => !HasReceipt(r)).Select(r => r.Platform).ToList();
	}

	public static bool IsLegacyText(PostHistoryDetails post)
	{
		return post.Kind == "Immediate" && post.ImageCount == 0 && post.Source is "post" or "rss-random";
	}
}
