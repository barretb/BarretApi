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

	public async Task<HistoryRetryResult> RetryAsync(RetryHistoryCommand command, CancellationToken ct)
	{
		var post = await _history.GetAsync(command.Id, ct);
		if (post is null)
		{
			return new(null);
		}

		var available = HistoryRetryPolicy.Available(post);
		var targets = new List<string>();
		if (ValidateTargets(post, command, available, targets) is { } error)
		{
			return new(null, error);
		}

		return await RetryAsync(post with { RetryablePlatforms = available }, targets, ct);
	}

	private string? ValidateTargets(PostHistoryDetails post, RetryHistoryCommand command,
		IReadOnlyList<string> available, List<string> targets)
	{
		var platforms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var requested in command.Platforms)
		{
			var matches = post.Results.Where(r => string.Equals(r.Platform, requested, StringComparison.OrdinalIgnoreCase)).ToList();
			if (matches.Count != 1 || HistoryRetryPolicy.HasReceipt(matches[0])
				|| !available.Contains(requested, StringComparer.OrdinalIgnoreCase) || !platforms.Add(matches[0].Platform))
			{
				return "Choose only available failed platforms without any published posts or segments.";
			}
			if (!command.ConfirmNotPublished && HistoryRetryPolicy.RequiresConfirmation(matches[0]))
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

	private async Task<HistoryRetryResult> RetryAsync(PostHistoryDetails post, List<string> targets, CancellationToken ct)
	{
		var snapshot = post.RetryBlob is null && post.Kind == "Scheduled"
			? new HistoryRetrySnapshot() : await LoadSnapshotAsync(post, targets, ct);
		if (snapshot is null)
		{
			return new(null, "The original content is unavailable. No post was sent.");
		}

		var source = await _sources.CheckAsync(post, snapshot, targets, ct);
		if (source is null)
		{
			return new(null, "The source has changed or is processing. Check its latest receipts.");
		}
		if (post.RetryBlob is null && source.Scheduled is { } record)
		{
			if (record.ImageUrls.Count != 0 || post.ImageCount != record.UploadedImages.Count
				|| post.Text != record.Text || !post.Hashtags.SequenceEqual(record.Hashtags))
			{
				return new(null, "The original scheduled content could not be verified.");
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
				return new(null, "The original scheduled uploads are unavailable.");
			}
		}

		var claimed = await _history.TryClaimRetryAsync(post, targets, ct);
		if (!claimed || !await _sources.ReserveAsync(source, ct))
		{
			return new(null, "Another operation changed this post. Reload history before continuing.");
		}

		return await PublishAsync(post, targets, snapshot, source);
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

	private async Task<HistoryRetrySnapshot?> LoadSnapshotAsync(PostHistoryDetails post, List<string> targets, CancellationToken ct)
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
					&& thread.Sum(s => s.Images.Count) == post.ImageCount) ? saved : null;
			}
			return targets.All(p => saved.ScheduledImages.GetValueOrDefault(p, saved.Images).Count == post.ImageCount)
				? saved : null;
		}
		catch (Exception ex) when (!ct.IsCancellationRequested)
		{
			_logger.LogWarning(ex, "Could not restore content from history {HistoryId}", post.Id);
			return null;
		}
	}
}
