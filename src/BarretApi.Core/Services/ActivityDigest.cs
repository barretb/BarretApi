using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using Microsoft.Extensions.Options;

namespace BarretApi.Core.Services;

public sealed class ActivityDigest(IPostHistoryRepository history, IJobRunRepository runs,
	IScheduledJobRepository jobs, IScheduledSocialPostRepository queue,
	IEmailNotificationService email, IOptions<EmailOptions> options, TimeProvider clock)
{
	private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
	private readonly IPostHistoryRepository _history = history;
	private readonly IJobRunRepository _runs = runs;
	private readonly IScheduledJobRepository _jobs = jobs;
	private readonly IScheduledSocialPostRepository _queue = queue;
	private readonly IEmailNotificationService _email = email;
	private readonly int _hour = options.Value.DailyDigestHourEastern;
	private readonly TimeProvider _clock = clock;
	private DateTime _sentDate;

	public async Task CheckAsync(CancellationToken ct)
	{
		var now = _clock.GetUtcNow();
		var local = TimeZoneInfo.ConvertTime(now, Eastern);
		if (_hour < 0 || local.Hour < _hour || local.Date == _sentDate)
		{
			return;
		}

		var yesterday = local.Date.AddDays(-1);
		var nextMidnight = TimeZoneInfo.ConvertTimeToUtc(local.Date.AddDays(1), Eastern);
		var status = await _email.SendReportAsync($"daily-digest:{yesterday:yyyy-MM-dd}",
			token => BuildAsync(yesterday, now, token), nextMidnight, ct);
		if (status == EmailDeliveryStatus.Accepted)
		{
			_sentDate = local.Date;
		}
	}

	private async Task<EmailReport> BuildAsync(DateTime day, DateTimeOffset now, CancellationToken ct)
	{
		// Convert each local midnight independently so both daylight-saving transitions are covered.
		DateTimeOffset from = TimeZoneInfo.ConvertTimeToUtc(day, Eastern);
		DateTimeOffset until = TimeZoneInfo.ConvertTimeToUtc(day.AddDays(1), Eastern);
		var posts = await ReadHistoryAsync(from, until, ct);
		var runs = await _runs.GetStartedBetweenAsync(from, until, ct);
		var upcoming = await ReadUpcomingAsync(now, ct);
		return new EmailReport($"BarretApi — activity for {day:MMM d, yyyy} (Eastern)", [
			SummarizeDeliveries(posts),
			SummarizeRuns(runs),
			Preview("Recent publishing attempts", posts.Select(Describe)),
			Preview("Next 24 hours (Eastern) · pending posts and next job runs", upcoming)
		]);
	}

	private async Task<List<PostHistoryDetails>> ReadHistoryAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
	{
		var posts = new List<PostHistoryDetails>();
		var query = new PostHistoryQuery { From = from, To = until.AddTicks(-1), PageSize = 100 };
		do
		{
			var page = await _history.ListAsync(query, ct);
			posts.AddRange(page.Posts);
			query = query with { ContinuationToken = page.ContinuationToken };
		}
		while (query.ContinuationToken is not null);
		return posts;
	}

	private async Task<IEnumerable<string>> ReadUpcomingAsync(DateTimeOffset now, CancellationToken ct)
	{
		var until = now.AddHours(24);
		var items = new List<(DateTimeOffset Time, string Label)>();
		var query = new ScheduledPostsQuery(ScheduledPostStatus.Pending, now, until.AddMilliseconds(-1), 100);
		do
		{
			var page = await _queue.ListAsync(query, ct);
			items.AddRange(page.Posts.Select(p => (p.ScheduledForUtc, $"Post — {Excerpt(p.Text)}")));
			query = query with { ContinuationToken = page.ContinuationToken };
		}
		while (query.ContinuationToken is not null);

		foreach (var job in await _jobs.GetAllAsync(ct))
		{
			if (job.IsEnabled && job.NextRunUtc is { } due && due >= now && due < until)
			{
				items.Add((due, $"Job — {job.DisplayName}"));
			}
		}
		return items.OrderBy(i => i.Time).Select(i => $"{TimeZoneInfo.ConvertTime(i.Time, Eastern):ddd h:mm tt} · {i.Label}");
	}

	private static ReportSection SummarizeDeliveries(List<PostHistoryDetails> posts)
	{
		var deliveries = posts.SelectMany(p => p.Results).ToList();
		var retries = posts.Count(IsRetry);
		var lines = new List<string>
		{
			$"Publishing attempts · {posts.Count} total · {retries} retried",
			$"Platform deliveries · {deliveries.Count(d => d.Success)} successful · {deliveries.Count(d => !d.Success)} failed",
			"Failed attempts include deliveries that later succeeded."
		};
		foreach (var group in deliveries.GroupBy(d => d.Platform).OrderBy(g => g.Key))
		{
			lines.Add($"{group.Key} · {group.Count(d => d.Success)} delivered, {group.Count(d => !d.Success)} failed");
		}
		return new ReportSection("Platform activity", lines);
	}

	private static ReportSection SummarizeRuns(IReadOnlyList<JobRunRecord> runs)
	{
		var lines = new List<string>
		{
			$"{runs.Count} total · {runs.Count(r => r.Status == JobRunStatus.Failed)} failed · {runs.Count(r => r.Status == JobRunStatus.Aborted)} aborted · {runs.Count(r => r.AttemptCount > 1)} used retries"
		};
		foreach (var group in runs.Where(r => r.Status != JobRunStatus.Succeeded).GroupBy(r => r.JobName).OrderByDescending(g => g.Count()).Take(20))
		{
			lines.Add($"{group.Key} · {group.Count()} failed or aborted");
		}
		return new ReportSection("Job runs", lines);
	}

	private static ReportSection Preview(string heading, IEnumerable<string> items)
	{
		var lines = items.Take(21).ToList();
		if (lines.Count > 20)
		{
			lines[20] = "More entries are available in the API.";
		}
		return new ReportSection(heading, lines.Count == 0 ? ["None"] : lines);
	}

	private static bool IsRetry(PostHistoryDetails post)
	{
		return post.RetryOfId is not null || post.ScheduledAttempt > 1 || post.Job?.Attempt > 1;
	}

	private static string Describe(PostHistoryDetails post)
	{
		var retry = IsRetry(post) ? "Retry · " : string.Empty;
		return $"{retry}{post.Job?.Name ?? post.Source} · {post.Status} · {Excerpt(post.Text)}";
	}

	private static string Excerpt(string text)
	{
		var line = text.ReplaceLineEndings(" ").Trim();
		return line.Length > 100 ? line[..100] + "…" : line;
	}
}
