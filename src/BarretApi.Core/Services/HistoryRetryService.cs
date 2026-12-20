using System.Text.Json;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using Microsoft.Extensions.Logging;

namespace BarretApi.Core.Services;

public sealed class HistoryRetryService(
	IPostHistoryRepository history,
	IScheduledPostImageStore store,
	SocialPostService publisher,
	PostHistoryWriter writer,
	HistoryRetrySources sources,
	ILogger<HistoryRetryService> logger) : IHistoryRetryService
{
	private readonly IPostHistoryRepository _history = history;
	private readonly IScheduledPostImageStore _store = store;
	private readonly SocialPostService _publisher = publisher;
	private readonly PostHistoryWriter _writer = writer;
	private readonly HistoryRetrySources _sources = sources;
	private readonly ILogger<HistoryRetryService> _logger = logger;

	private sealed record PreparedRetry(PostHistoryDetails Post, IReadOnlyList<string> Targets,
		HistoryRetrySnapshot Snapshot, HistoryRetrySources.Source Source);

	public async Task<IReadOnlyList<RetryPreviewSegment>?> PreviewAsync(string id, string platform, CancellationToken ct)
	{
		try
		{
			// Review precedes the operator's confirmation. Never claim or reserve a delivery here.
			var (retry, _) = await PrepareAsync(id, [platform], requireConfirmation: false, ct);
			return retry is null ? null
				: await _publisher.PreviewRetryAsync(retry.Targets.Single(), retry.Post, retry.Snapshot, ct);
		}
		catch (Exception ex) when (!ct.IsCancellationRequested)
		{
			_logger.LogWarning(ex, "Could not preview history {HistoryId} for {Platform}", id, platform);
			return null;
		}
	}

	public async Task<HistoryRetryResult> RetryAsync(RetryHistoryCommand command, CancellationToken ct)
	{
		var (retry, conflict) = await PrepareAsync(command.Id, command.Platforms, !command.ConfirmNotPublished, ct);
		if (retry is null)
		{
			return new(null, conflict);
		}

		var claimed = await _history.TryClaimRetryAsync(retry.Post, retry.Targets, ct);
		if (!claimed || !await _sources.ReserveAsync(retry.Source, ct))
		{
			return new(null, "Another operation changed this post. Reload history before continuing.");
		}

		return await PublishAsync(retry.Post, retry.Targets, retry.Snapshot, retry.Source);
	}

	private string? ValidateTargets(PostHistoryDetails post, IReadOnlyList<string> requestedPlatforms,
		bool requireConfirmation, List<string> targets)
	{
		var platforms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var requested in requestedPlatforms)
		{
			var matches = post.Results.Where(r => string.Equals(r.Platform, requested, StringComparison.OrdinalIgnoreCase)).ToList();
			if (matches.Count != 1 || HistoryRetryPolicy.HasReceipt(matches[0])
				|| post.RetryablePlatforms?.Contains(requested, StringComparer.OrdinalIgnoreCase) != true
				|| !platforms.Add(matches[0].Platform))
			{
				return "Choose only available failed platforms without any published posts or segments.";
			}
			if (requireConfirmation && HistoryRetryPolicy.RequiresConfirmation(matches[0]))
			{
				return "Check the provider for the post first, then set confirmNotPublished to true if absent.";
			}
		}

		targets.AddRange(platforms);
		if (targets.Count == 0 || _publisher.GetTargetPlatformNames(targets).Count != targets.Count)
		{
			return "Select at least one failed platform. All selected platforms must be configured.";
		}
		return null;
	}

	private async Task<(PreparedRetry? Retry, string? Conflict)> PrepareAsync(string id,
		IReadOnlyList<string> requested, bool requireConfirmation, CancellationToken ct)
	{
		var entry = await _history.GetAsync(id, ct);
		if (entry is null)
		{
			return (null, null);
		}

		var post = entry with { RetryablePlatforms = HistoryRetryPolicy.Available(entry) };
		var targets = new List<string>();
		if (ValidateTargets(post, requested, requireConfirmation, targets) is { } error)
		{
			return (null, error);
		}

		return await RestoreAsync(post, targets, ct);
	}

	private async Task<(PreparedRetry? Retry, string? Conflict)> RestoreAsync(PostHistoryDetails post,
		IReadOnlyList<string> targets, CancellationToken ct)
	{
		var snapshot = post.RetryBlob is null && post.Kind == "Scheduled"
			? new HistoryRetrySnapshot() : await LoadSnapshotAsync(post, targets, ct);
		if (snapshot is null)
		{
			return (null, "The original content is unavailable. No post was sent.");
		}

		var source = await _sources.CheckAsync(post, snapshot, targets, ct);
		if (source is null)
		{
			return (null, "The source has changed or is processing. Check its latest receipts.");
		}
		if (post.RetryBlob is null && source.Scheduled is { } record)
		{
			if (record.ImageUrls.Count != 0 || post.ImageCount != record.UploadedImages.Count
				|| post.Text != record.Text || !post.Hashtags.SequenceEqual(record.Hashtags))
			{
				return (null, "The original scheduled content could not be verified.");
			}
			try
			{
				snapshot = new HistoryRetrySnapshot
				{
					AutoThread = record.AutoThread,
					Images = await ScheduledSocialPostProcessor.LoadUploadsAsync(record, _store, ct)
				};
			}
			catch (Exception ex) when (!ct.IsCancellationRequested)
			{
				_logger.LogWarning(ex, "Missing scheduled uploads for history {HistoryId}", post.Id);
				return (null, "The original scheduled uploads are unavailable.");
			}
		}

		return (new PreparedRetry(post, targets, snapshot, source), null);
	}

	private async Task<HistoryRetryResult> PublishAsync(PostHistoryDetails post, IReadOnlyList<string> targets,
		HistoryRetrySnapshot snapshot, HistoryRetrySources.Source source)
	{
		// Persist the outcome even if the caller disconnects after we start sending.
		using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
		var started = DateTimeOffset.UtcNow;
		var results = await Task.WhenAll(targets.Select(p => _publisher.RetryPlatformAsync(p, post, snapshot, timeout.Token)));
		try
		{
			return new(await _writer.RecordRetryAsync(post, started, results, source.Scheduled?.AttemptCount));
		}
		finally
		{
			using var saving = new CancellationTokenSource(TimeSpan.FromSeconds(30));
			await _sources.CompleteAsync(source, results, saving.Token);
		}
	}

	private async Task<HistoryRetrySnapshot?> LoadSnapshotAsync(PostHistoryDetails post, IReadOnlyList<string> targets, CancellationToken ct)
	{
		if (post.RetryBlob is null)
		{
			// Older plain text posts have no private content. A recorded thread
			// proves auto-threading was enabled, even if its first segment failed.
			return HistoryRetryPolicy.IsLegacyText(post)
				? new HistoryRetrySnapshot { AutoThread = post.Results.Any(r => r.Segments?.Count > 0) }
				: null;
		}

		try
		{
			var bytes = await _store.DownloadAsync(post.RetryBlob, ct);
			var saved = JsonSerializer.Deserialize<HistoryRetrySnapshot>(bytes);
			if (saved is null)
			{
				return null;
			}
			if (post.Source == "thread")
			{
				return targets.All(p => saved.Threads.TryGetValue(p, out var thread) && thread.Count > 0
					&& thread.All(s => s.ImageUrls.Count == 0)
					&& thread.Sum(s => s.Images.Count) == post.ImageCount) ? saved : null;
			}
			return targets.All(p => saved.ImagesFor(p).Count == post.ImageCount)
				? saved : null;
		}
		catch (Exception ex) when (!ct.IsCancellationRequested)
		{
			_logger.LogWarning(ex, "Could not restore content from history {HistoryId}", post.Id);
			return null;
		}
	}
}
