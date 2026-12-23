using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace BarretApi.Core.Services;

public sealed class PostHistoryWriter(IPostHistoryRepository repository, ILogger<PostHistoryWriter> logger,
	IScheduledPostImageStore? store = null)
{
	private readonly IScheduledPostImageStore? _store = store;
	private readonly IPostHistoryRepository _repository = repository;
	private readonly ILogger<PostHistoryWriter> _logger = logger;

	internal Task<PostHistoryDetails?> RecordScheduledAsync(ScheduledSocialPostRecord record, IReadOnlyList<PlatformPostResult> results)
	{
		var post = new SocialPost
		{
			Source = record.UploadedImages.Count > 0 ? "upload" : "post",
			Text = record.Text,
			AutoThread = record.AutoThread,
			Hashtags = record.Hashtags,
			ScheduledPostId = record.ScheduledPostId,
			ScheduledForUtc = record.ScheduledForUtc
		};
		return WriteAsync(post, results, record.LastAttemptedAtUtc ?? DateTimeOffset.UtcNow,
			record.ImageUrls.Count + record.UploadedImages.Count, record.AttemptCount);
	}

	internal Task<PostHistoryDetails?> RecordAsync(SocialPost post, IReadOnlyList<PlatformPostResult> results, DateTimeOffset started,
		PostingJobDetails? delivery, IReadOnlyList<string> retrying, IReadOnlyList<ImageData> images)
	{
		return WriteAsync(post, results, started, post.Images.Count + post.ImageUrls.Count, null, delivery,
			retrying, images);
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
		return WriteAsync(post, results.Select(ThreadResult).ToList(), started,
			thread.Segments.Sum(s => s.Images.Count + s.ImageUrls.Count), null, threads: results);
	}

	internal static PlatformPostResult ThreadResult(ThreadPostingResult result)
	{
		return new PlatformPostResult
		{
			Platform = result.Platform,
			Success = result.Success,
			PostId = result.SegmentResults.FirstOrDefault()?.PostId,
			PostUrl = result.SegmentResults.FirstOrDefault()?.PostUrl,
			ErrorCode = result.ErrorCode ?? result.SegmentResults.FirstOrDefault(s => !s.Success)?.ErrorCode,
			ThreadResults = result.SegmentResults
		};
	}

	private async Task<PostHistoryDetails?> WriteAsync(SocialPost post, IReadOnlyList<PlatformPostResult> results,
		DateTimeOffset started, int imageCount, int? scheduledAttempt, PostingJobDetails? delivery = null,
		IReadOnlyList<string>? retrying = null, IReadOnlyList<ImageData>? images = null, IReadOnlyList<ThreadPostingResult>? threads = null)
	{
		var id = NewId(started);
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
				PublicationId = post.PublicationId,
				ArchiveUrl = post.Source is "rss-random" or OnThisDayCommand.Source ? post.Fields?.Url : null,
				ArchiveEntryIdentity = post.Source is "rss-random" or OnThisDayCommand.Source ? post.EntryIdentity : null,
				Job = job,
				ScheduledPostId = post.ScheduledPostId,
				ScheduledForUtc = post.ScheduledForUtc,
				ScheduledAttempt = scheduledAttempt,
				Text = post.Text,
				Hashtags = post.Hashtags,
				ImageCount = imageCount,
				RetryablePlatforms = [],
				Results = deliveries,
				Status = GetStatus(deliveries)
			};

			if (_store is not null && deliveries.Any(r => !r.Success))
			{
				entry = await SaveSnapshotAsync(entry, post, results, retrying ?? [], images, threads);
			}

			// Delivery has already happened. A disconnected caller or a history outage
			// must never turn a successful publish into a retry.
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
			await _repository.AddAsync(entry, timeout.Token);
			return entry;
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Could not record post history {HistoryId} for {Source}", id, post.Source);
			return null;
		}
	}

	private static string NewId(DateTimeOffset started)
	{
		return $"{DateTimeOffset.MaxValue.Ticks - started.UtcTicks:D19}-{Guid.NewGuid():N}";
	}

	private async Task<PostHistoryDetails> SaveSnapshotAsync(PostHistoryDetails entry, SocialPost post,
		IReadOnlyList<PlatformPostResult> results, IReadOnlyList<string> retrying, IReadOnlyList<ImageData>? images,
		IReadOnlyList<ThreadPostingResult>? threads)
	{
		try
		{
			var candidates = entry.Results.Where(r => !HistoryRetryPolicy.HasReceipt(r))
				.Select(r => r.Platform).Except(retrying, StringComparer.OrdinalIgnoreCase).ToList();
			if (candidates.Count == 0)
			{
				return entry;
			}
			var snapshot = new HistoryRetrySnapshot
			{
				AutoThread = post.AutoThread,
				TipId = post.TipId,
				EntryIdentity = post.EntryIdentity,
				PromotionRunId = post.PromotionRunId,
				Images = images ?? [],
				// The one-off queue resolves URLs separately for each target.
				ScheduledImages = entry.ScheduledAttempt is null ? [] : results
					.Where(r => candidates.Contains(r.Platform) && r.ResolvedImages?.Count == entry.ImageCount)
					.ToDictionary(r => r.Platform, r => r.ResolvedImages!),
				Segments = results.Where(r => r.PreparedSegments is not null && candidates.Contains(r.Platform))
					.ToDictionary(r => r.Platform, r => r.PreparedSegments!),
				Threads = threads?.Where(r => r.PreparedThread is not null && candidates.Contains(r.Platform))
					.ToDictionary(r => r.Platform, r => r.PreparedThread!) ?? []
			};
			if (threads is not null)
			{
				candidates.RemoveAll(p => !snapshot.Threads.ContainsKey(p));
			}
			else if (entry.ScheduledAttempt is not null && entry.ImageCount > 0)
			{
				candidates.RemoveAll(p => !snapshot.ScheduledImages.ContainsKey(p));
			}
			else if (snapshot.Images.Count != entry.ImageCount)
			{
				return entry;
			}
			if (candidates.Count == 0)
			{
				return entry;
			}
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
			var blob = await _store!.UploadAsync($"history/{entry.Id}", 0, JsonSerializer.SerializeToUtf8Bytes(snapshot),
				"application/json", timeout.Token);
			return entry with { RetryBlob = blob, RetryablePlatforms = candidates };
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Failed to preserve retry content for history {HistoryId}", entry.Id);
			return entry;
		}
	}

	internal async Task<PostHistoryDetails> RecordRetryAsync(PostHistoryDetails parent, DateTimeOffset started,
		IReadOnlyList<PlatformPostResult> results, int? scheduledAttempt)
	{
		var deliveries = results.Select(ToDelivery).ToList();
		var entry = parent with
		{
			Id = NewId(started),
			Version = null,
			RetryOfId = parent.Id,
			AttemptedAtUtc = started,
			CompletedAtUtc = DateTimeOffset.UtcNow,
			ScheduledAttempt = scheduledAttempt,
			Job = parent.Job is null ? null : parent.Job with { Trigger = "HistoryRetry", Attempt = parent.Job.Attempt + 1 },
			Results = deliveries,
			Status = GetStatus(deliveries),
			RetryablePlatforms = deliveries.Where(r => !HistoryRetryPolicy.HasReceipt(r)).Select(r => r.Platform).ToList()
		};
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		await _repository.AddAsync(entry, timeout.Token);
		return entry;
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
