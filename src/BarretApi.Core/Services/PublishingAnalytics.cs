using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

public sealed record DeliverySummary(string Name, int Publications, int Attempts, int Successful, int Failed, int Retries,
	decimal? SuccessPercent);

public sealed record PublishingReport(DateTimeOffset FromUtc, DateTimeOffset UntilUtc, DeliverySummary Overall,
	List<DeliverySummary> Platforms, List<DeliverySummary> Sources, List<DeliverySummary> Days);

public sealed class PublishingAnalytics(IPostHistoryRepository history, TimeProvider clock)
{
	private readonly IPostHistoryRepository _history = history;
	private readonly TimeProvider _clock = clock;

	public async Task<PublishingReport> ReadAsync(int days, CancellationToken ct)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(days, 365);
		var now = _clock.GetUtcNow();
		var from = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(1 - days);
		var query = new PostHistoryQuery { From = from, To = now, PageSize = 100 };
		var totals = new Counter();
		var platforms = new Dictionary<string, Counter>();
		var sources = new Dictionary<string, Counter>();
		var daily = new Dictionary<string, Counter>();
		do
		{
			var page = await _history.ListAsync(query, ct);
			foreach (var entry in page.Posts)
			{
				var day = entry.AttemptedAtUtc.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
				foreach (var delivery in entry.Results)
				{
					totals.Add(entry, delivery);
					For(platforms, delivery.Platform).Add(entry, delivery);
					For(sources, entry.Source).Add(entry, delivery);
					For(daily, day).Add(entry, delivery);
				}
			}
			query = query with { ContinuationToken = page.ContinuationToken };
		} while (query.ContinuationToken is not null);
		return new(from, now, totals.Summarize("all"), Summaries(platforms), Summaries(sources), Summaries(daily));
	}

	private static Counter For(Dictionary<string, Counter> groups, string key)
	{
		if (!groups.TryGetValue(key, out var counter))
		{
			groups[key] = counter = new();
		}
		return counter;
	}

	private static List<DeliverySummary> Summaries(Dictionary<string, Counter> groups)
	{
		return groups.OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Value.Summarize(g.Key)).ToList();
	}

	private sealed class Counter
	{
		private readonly HashSet<string> _publications = [];
		private int _attempts;
		private int _successful;
		private int _retries;

		public void Add(PostHistoryDetails entry, PostDeliveryDetails delivery)
		{
			_publications.Add(entry.ScheduledPostId ?? entry.PublicationId ?? entry.Job?.PublicationId ?? entry.RetryOfId ?? entry.Id);
			_attempts++;
			if (delivery.Success)
			{
				_successful++;
			}
			if (entry.RetryOfId is not null || entry.ScheduledAttempt > 1 || entry.Job?.Attempt > 1)
			{
				_retries++;
			}
		}

		public DeliverySummary Summarize(string name)
		{
			return new(name, _publications.Count, _attempts, _successful, _attempts - _successful, _retries,
				_attempts == 0 ? null : Math.Round(100m * _successful / _attempts, 2));
		}
	}
}
