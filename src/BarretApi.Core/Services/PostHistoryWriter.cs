using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using Microsoft.Extensions.Logging;

namespace BarretApi.Core.Services;

public sealed class PostHistoryWriter(IPostHistoryRepository repository, ILogger<PostHistoryWriter> logger)
{
	private readonly IPostHistoryRepository _repository = repository;
	private readonly ILogger<PostHistoryWriter> _logger = logger;

	internal Task RecordScheduledAsync(ScheduledSocialPostRecord record, IReadOnlyList<PlatformPostResult> results)
	{
		var post = new SocialPost
		{
			Source = record.UploadedImages.Count > 0 ? "upload" : "post",
			Text = record.Text,
			Hashtags = record.Hashtags,
			ScheduledPostId = record.ScheduledPostId,
			ScheduledForUtc = record.ScheduledForUtc
		};
		return WriteAsync(post, results, record.LastAttemptedAtUtc ?? DateTimeOffset.UtcNow,
			record.ImageUrls.Count + record.UploadedImages.Count, record.AttemptCount);
	}

	internal Task RecordAsync(SocialPost post, IReadOnlyList<PlatformPostResult> results, DateTimeOffset started,
		PostingJobDetails? delivery = null)
	{
		return WriteAsync(post, results, started, post.Images.Count + post.ImageUrls.Count, null, delivery);
	}

	internal Task RecordThreadAsync(SocialThread thread, IReadOnlyList<ThreadPostingResult> results, DateTimeOffset started)
	{
		var post = new SocialPost
		{
			Source = "thread",
			TargetPlatforms = thread.TargetPlatforms,
			Text = string.Join("\n\n", thread.Segments.Select(s => s.Text)),
			Hashtags = thread.Segments.SelectMany(s => s.Hashtags).ToList()
		};
		var deliveries = results.Select(result => new PlatformPostResult
		{
			Platform = result.Platform,
			Success = result.Success,
			PostId = result.SegmentResults.FirstOrDefault()?.PostId,
			PostUrl = result.SegmentResults.FirstOrDefault()?.PostUrl,
			ErrorCode = result.ErrorCode ?? result.SegmentResults.FirstOrDefault(s => !s.Success)?.ErrorCode,
			ThreadResults = result.SegmentResults
		}).ToList();
		return WriteAsync(post, deliveries, started, thread.Segments.Sum(s => s.Images.Count + s.ImageUrls.Count), null);
	}

	private async Task WriteAsync(SocialPost post, IReadOnlyList<PlatformPostResult> results,
		DateTimeOffset started, int imageCount, int? scheduledAttempt, PostingJobDetails? delivery = null)
	{
		var id = $"{DateTimeOffset.MaxValue.Ticks - started.UtcTicks:D19}-{Guid.NewGuid():N}";
		try
		{
			var job = delivery ?? PostingJobScope.Current?.Details;
			// Automated batches already include all their outcomes, including unavailable targets.
			var missing = delivery is not null
				? []
				: post.TargetPlatforms.Except(results.Select(r => r.Platform), StringComparer.OrdinalIgnoreCase);
			var deliveries = results.Select(ToDelivery).ToList();
			deliveries.AddRange(missing.Select(platform => new PostDeliveryDetails
			{
				Platform = platform,
				Success = false,
				ErrorCode = "PLATFORM_NOT_CONFIGURED"
			}));
			var entry = new PostHistoryDetails
			{
				Id = id,
				AttemptedAtUtc = started,
				CompletedAtUtc = DateTimeOffset.UtcNow,
				Kind = scheduledAttempt.HasValue ? "Scheduled" : job is null ? "Immediate" : "Automated",
				Source = post.Source,
				Job = job,
				ScheduledPostId = post.ScheduledPostId,
				ScheduledForUtc = post.ScheduledForUtc,
				ScheduledAttempt = scheduledAttempt,
				Text = post.Text,
				Hashtags = post.Hashtags,
				ImageCount = imageCount,
				Results = deliveries,
				Status = GetStatus(deliveries)
			};

			// Delivery has already happened. A disconnected caller or a history outage
			// must never turn a successful publish into a retry.
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
			await _repository.AddAsync(entry, timeout.Token);
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Could not record post history {HistoryId} for {Source}", id, post.Source);
		}
	}

	private static string GetStatus(IReadOnlyList<PostDeliveryDetails> results)
	{
		if (results.Count > 0 && results.All(r => r.Success))
		{
			return "Succeeded";
		}

		return results.Any(r => r.Success || r.Segments?.Any(s => s.Success) == true) ? "Partial" : "Failed";
	}

	private static PostDeliveryDetails ToDelivery(PlatformPostResult result)
	{
		// Provider messages may contain credentials or private download URLs.
		return new PostDeliveryDetails
		{
			Platform = result.Platform,
			Success = result.Success,
			PostId = result.PostId,
			PostUrl = result.PostUrl,
			PublishedText = result.Success || result.ThreadResults?.FirstOrDefault()?.Success == true
				? result.PublishedText : null,
			ErrorCode = result.Success ? null : result.ErrorCode ?? "UNKNOWN_ERROR",
			Segments = result.ThreadResults?.Select(ToDelivery).ToList()
		};
	}
}
