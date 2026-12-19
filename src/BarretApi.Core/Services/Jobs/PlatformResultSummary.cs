using BarretApi.Core.Models;

namespace BarretApi.Core.Services.Jobs;

/// <summary>
/// Summarizes final receipts after any platform-specific delivery attempts.
/// </summary>
internal static class PlatformResultSummary
{
    public static JobExecutionResult ToResult(
        IReadOnlyList<PlatformPostResult> results,
        string subject)
    {
        if (results.Count == 0)
        {
            return JobExecutionResult.Fail("No target platforms were configured for this job.");
        }

        var failures = results.Where(r => !r.Success).ToList();
        if (failures.Count == 0)
        {
            var platforms = string.Join(", ", results.Select(r => r.Platform));
            return JobExecutionResult.Ok($"Posted \"{subject}\" to {platforms}.");
        }

        var failureDetail = string.Join(
            "; ",
            failures.Select(f => $"{f.Platform}: {f.ErrorMessage ?? f.ErrorCode ?? "failed"}"));

        if (failures.Count == results.Count)
        {
            return JobExecutionResult.Fail($"Failed to post \"{subject}\" — {failureDetail}", $"Failed to post \"{subject}\".");
        }

        var succeeded = results.Where(r => r.Success).ToList();
        var succeededPlatforms = string.Join(", ", succeeded.Select(r => r.Platform));

        return JobExecutionResult.PartialSuccess(
            $"Posted \"{subject}\" to {succeededPlatforms}. Failed on {failureDetail}.",
            failureDetail);
    }
}
