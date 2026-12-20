using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

public sealed class TestFailureNotificationService(IEmailNotificationService email)
{
	private const string JobName = "[TEST] Power Automate Tip of the Day";
	private const string JobType = "tip-of-day";
	private const string RunId = "test-email-only";
	private const string HistoryId = "0000000000000000000-00000000000000000000000000000000";
	private const string Notice = "TEST ONLY. No social posts were attempted. The IDs and failures below are simulated. Please do not run the example requests.";
	private readonly IEmailNotificationService _email = email;

	public Task<EmailDeliveryStatus> SendAsync(CancellationToken ct)
	{
		var context = new Dictionary<string, string>
		{
			["JobName"] = JobName,
			["JobType"] = JobType,
			["RunId"] = RunId,
			["Attempts"] = "3",
			["ConsecutiveFailures"] = "1",
			["NextRunUtc"] = "none"
		};
		return _email.SendPostFailureNotificationAsync($"job:{JobName}", BuildTestEmail(), context, ct);
	}

	private static string BuildTestEmail()
	{
		PlatformPostResult[] results =
		[
			new() { Platform = "bluesky", Success = true },
			new() { Platform = "mastodon", Success = false, ErrorCode = "RATE_LIMITED" },
			new() { Platform = "linkedin", Success = false, ErrorCode = "PLATFORM_ERROR" }
		];
		var failures = new AutomatedPostFailures();
		failures.RecordBatch(JobType, 3, results, [], CreateSampleHistory(results));
		return $"{Notice}{Environment.NewLine}{Environment.NewLine}{failures.BuildEmail()}";
	}

	// The formatter needs a receipt for retry guidance. This sample exists only in memory.
	private static PostHistoryDetails CreateSampleHistory(PlatformPostResult[] results)
	{
		return new PostHistoryDetails
		{
			Id = HistoryId,
			Kind = "Automated",
			Source = JobType,
			Status = "Partial",
			AttemptedAtUtc = DateTimeOffset.UnixEpoch,
			CompletedAtUtc = DateTimeOffset.UnixEpoch,
			Job = new PostingJobDetails(JobName, RunId, "Scheduled", 3) { PublicationId = Guid.Empty.ToString("N") },
			Text = string.Empty,
			Hashtags = [],
			Results = results.Select(r => new PostDeliveryDetails
			{
				Platform = r.Platform,
				Success = r.Success,
				ErrorCode = r.ErrorCode
			}).ToList(),
			RetryablePlatforms = ["mastodon", "linkedin"]
		};
	}
}
