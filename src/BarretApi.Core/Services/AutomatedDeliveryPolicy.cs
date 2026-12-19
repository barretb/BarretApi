using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

internal static class AutomatedDeliveryPolicy
{
	public static bool CanRetry(PlatformPostResult result)
	{
		if (result.Success || result.PostId is not null || result.PostUrl is not null)
		{
			return false;
		}

		if (result.ThreadResults is { Count: > 0 } segments)
		{
			// THREAD_BROKEN represents unsent segments following a rejection.
			return segments.Any(s => s.ErrorCode != "THREAD_BROKEN")
				&& segments.All(s => s.ErrorCode == "THREAD_BROKEN" ? !s.Success && s.PostId is null && s.PostUrl is null : CanRetry(s));
		}

		return result.ErrorCode is "RATE_LIMITED" or "IMAGE_DOWNLOAD_FAILED"
			or "IMAGE_UPLOAD_FAILED" or "CONFIGURATION_FAILED";
	}

	public static bool RequiresReview(PlatformPostResult result)
	{
		if (result.Success)
		{
			return false;
		}
		if (result.PostId is not null || result.PostUrl is not null)
		{
			return true;
		}
		if (result.ThreadResults is { Count: > 0 } segments)
		{
			return segments.Any(s => s.Success || (s.ErrorCode != "THREAD_BROKEN" && RequiresReview(s)));
		}

		return !CanRetry(result) && result.ErrorCode is not ("AUTH_FAILED" or "VALIDATION_FAILED" or "PLATFORM_NOT_CONFIGURED");
	}
}
