using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

// The history claim prevents a second operator retry. Also coordinate with
// the source of the post so a queue worker or later feed poll cannot replay it.
public sealed class HistoryRetrySources(IScheduledSocialPostRepository scheduled,
	IBlogPostPromotionRepository promotions, ITipOfDayRepository tips)
{
	private readonly IScheduledSocialPostRepository _scheduled = scheduled;
	private readonly IBlogPostPromotionRepository _promotions = promotions;
	private readonly ITipOfDayRepository _tips = tips;

	internal sealed record Source(ScheduledSocialPostRecord? Scheduled = null,
		BlogPostPromotionRecord? Promotion = null, bool Reminder = false, string? TipId = null);

	internal async Task<Source?> CheckAsync(PostHistoryDetails post, HistoryRetrySnapshot snapshot,
		IReadOnlyList<string> targets, CancellationToken ct)
	{
		if (post.Kind == "Scheduled")
		{
			var record = post.ScheduledPostId is null ? null : await _scheduled.GetByIdAsync(post.ScheduledPostId, ct);
			if (record is null || !record.DeliveryTrackingEnabled || post.ScheduledAttempt is not int attempt
				|| attempt < (record.HistoryRetryBaseAttempt ?? record.AttemptCount) || attempt > record.AttemptCount
				|| record.Status is not (ScheduledPostStatus.Failed or ScheduledPostStatus.NeedsReview)
				|| targets.Any(p => !CanRetryScheduled(record, p)))
			{
				return null;
			}
			return new(Scheduled: record);
		}
		if (post.Source is "rss-promotion" or "rss-reminder")
		{
			if (snapshot.EntryIdentity is null || snapshot.PromotionRunId is null)
			{
				return null;
			}
			var record = await _promotions.GetByEntryIdentityAsync(snapshot.EntryIdentity, ct);
			var reminder = post.Source == "rss-reminder";
			if (record is null || (reminder ? record.ReminderRunId : record.InitialRunId) != snapshot.PromotionRunId)
			{
				return null;
			}
			var status = reminder ? record.ReminderPostStatus : record.InitialPostStatus;
			return status == PostAttemptStatus.Succeeded ? new() : new(Promotion: record, Reminder: reminder);
		}
		return new(TipId: snapshot.TipId);
	}

	private static bool CanRetryScheduled(ScheduledSocialPostRecord record, string platform)
	{
		var matches = record.DeliveryResults.Where(r => string.Equals(r.Platform, platform, StringComparison.OrdinalIgnoreCase)).ToList();
		return record.TargetPlatforms.Contains(platform, StringComparer.OrdinalIgnoreCase)
			&& matches.Count == 1 && !ScheduledPostManagementService.HasPublishedEvidence(matches[0]);
	}

	internal async Task<bool> ReserveAsync(Source source, CancellationToken ct)
	{
		if (source.Scheduled is { } record)
		{
			var now = DateTimeOffset.UtcNow;
			record.HistoryRetryBaseAttempt ??= record.AttemptCount;
			record.Status = ScheduledPostStatus.Processing;
			record.AttemptCount++;
			record.LastAttemptedAtUtc = now;
			record.LeaseExpiresAtUtc = now + ScheduledPostClaimPolicy.LeaseDuration;
			record.LastManagementAction = "HistoryRetry";
			record.ManagementNote = null;
			return await _scheduled.TryUpdateAsync(record, ct);
		}
		if (source.Promotion is { } entry)
		{
			if (source.Reminder)
			{
				entry.ReminderPostStatus = PostAttemptStatus.NeedsReview;
			}
			else
			{
				entry.InitialPostStatus = PostAttemptStatus.NeedsReview;
			}
			return await _promotions.TryReserveAsync(entry, ct);
		}
		return true;
	}

	internal async Task CompleteAsync(Source source, IReadOnlyList<PlatformPostResult> results, CancellationToken ct)
	{
		if (source.Scheduled is { } record)
		{
			foreach (var result in results)
			{
				record.DeliveryResults.RemoveAll(r => string.Equals(r.Platform, result.Platform, StringComparison.OrdinalIgnoreCase));
				record.DeliveryResults.Add(ScheduledSocialPostProcessor.WithoutExceptions(result));
			}
			ScheduledSocialPostProcessor.SetDeliveryOutcome(record);
			record.LeaseExpiresAtUtc = null;
			await _scheduled.SaveClaimAsync(record, ct);
		}
		if (!results.Any(r => r.Success))
		{
			return;
		}
		if (source.TipId is { } tipId)
		{
			await _tips.MarkPostedAsync(tipId, DateTimeOffset.UtcNow, ct);
		}
		if (source.Promotion is { } entry)
		{
			if (source.Reminder)
			{
				entry.ReminderPostStatus = PostAttemptStatus.Succeeded;
				entry.ReminderPostSucceededAtUtc = DateTimeOffset.UtcNow;
				entry.ReminderPostResultCode = "OK";
			}
			else
			{
				entry.InitialPostStatus = PostAttemptStatus.Succeeded;
				entry.InitialPostSucceededAtUtc = DateTimeOffset.UtcNow;
				entry.InitialPostResultCode = "OK";
			}
			await _promotions.UpsertAsync(entry, ct);
		}
	}
}
