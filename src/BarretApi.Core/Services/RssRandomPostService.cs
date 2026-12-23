using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using Microsoft.Extensions.Logging;

namespace BarretApi.Core.Services;

public sealed class RssRandomPostService(
    IBlogFeedReader blogFeedReader,
    SocialPostService socialPostService,
    ILogger<RssRandomPostService> logger,
    ArchiveCooldown cooldown,
    TimeProvider clock,
    ISocialCardGenerator? cards = null)
    : IRssRandomPostService
{
    private readonly IBlogFeedReader _blogFeedReader = blogFeedReader;
    private readonly SocialPostService _socialPostService = socialPostService;
    private readonly ILogger<RssRandomPostService> _logger = logger;
    private readonly ArchiveCooldown _cooldown = cooldown;
    private readonly TimeProvider _clock = clock;
    private readonly ISocialCardGenerator? _cards = cards;
    private readonly SemaphoreSlim _selectionLock = new(1, 1);

    public async Task<RssRandomPostResult> SelectAndPostAsync(
        RssRandomPostQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(query.CooldownDays);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.CooldownDays, RssRandomPostQuery.MaximumCooldownDays);
        _logger.LogInformation("Fetching RSS feed from {FeedUrl}", query.FeedUrl);
        var entries = await _blogFeedReader.ReadEntriesAsync(query.FeedUrl, cancellationToken);
        var eligible = entries.ToList();
        _logger.LogInformation("Feed returned {TotalEntries} entries", eligible.Count);

        if (query.ExcludeTags.Count > 0)
        {
            var beforeCount = eligible.Count;
            eligible = eligible
                .Where(e => !e.Tags.Any(t => query.ExcludeTags.Any(et => et.Equals(t, StringComparison.OrdinalIgnoreCase))))
                .ToList();
            _logger.LogInformation(
                "Tag exclusion filter removed {RemovedCount} entries, {RemainingCount} remaining",
                beforeCount - eligible.Count,
                eligible.Count);
        }

        if (query.MaxAgeDays.HasValue)
        {
            var beforeCount = eligible.Count;
            var cutoff = _clock.GetUtcNow().AddDays(-query.MaxAgeDays.Value);
            eligible = eligible
                .Where(e => e.PublishedAtUtc >= cutoff)
                .ToList();
            _logger.LogInformation(
                "Recency filter (MaxAgeDays={MaxAgeDays}) removed {RemovedCount} entries, {RemainingCount} remaining",
                query.MaxAgeDays.Value,
                beforeCount - eligible.Count,
                eligible.Count);
        }

        if (eligible.Count == 0)
        {
            _logger.LogWarning("No eligible entries remain after filtering for feed {FeedUrl}", query.FeedUrl);
            throw new InvalidOperationException("Feed returned no eligible entries.");
        }

        // The singleton serves both scheduled runs and direct requests. Wait for the
        // previous result to land in history before making the next selection.
        await _selectionLock.WaitAsync(cancellationToken);
        try
        {
            if (query.CooldownDays > 0)
            {
                await _cooldown.ExcludeRecentAsync(eligible, query.FeedUrl, _clock.GetUtcNow().AddDays(-query.CooldownDays), cancellationToken);
            }
            return await SelectAsync(eligible, query, cancellationToken);
        }
        finally
        {
            _selectionLock.Release();
        }
    }

    private async Task<RssRandomPostResult> SelectAsync(List<BlogFeedEntry> eligible, RssRandomPostQuery query, CancellationToken cancellationToken)
    {
        if (eligible.Count == 0)
        {
            throw new ArchiveCooldownException();
        }
		var selectedEntry = eligible[Random.Shared.Next(eligible.Count)];
		if (!query.DryRun && PostingJobScope.Current is { } job)
		{
			while (!await job.TryBeginAsync(selectedEntry.CanonicalUrl, null, false, cancellationToken))
			{
				eligible.Remove(selectedEntry);
				if (eligible.Count == 0)
				{
					throw new ArchiveCooldownException();
				}
				selectedEntry = eligible[Random.Shared.Next(eligible.Count)];
			}
		}
        _logger.LogInformation(
            "Selected entry {EntryTitle} ({EntryUrl}) from {EligibleCount} eligible entries",
            selectedEntry.Title,
            selectedEntry.CanonicalUrl,
            eligible.Count);

        var socialPost = BuildSocialPost(selectedEntry, query);
        var platformResults = query.DryRun
            ? await _socialPostService.PreviewAsync(socialPost, cancellationToken)
            : await _socialPostService.PostAsync(socialPost, cancellationToken);

        var successCount = platformResults.Count(r => r.Success);
        var failCount = platformResults.Count(r => !r.Success);
        _logger.LogInformation(
            "Archive {Operation} complete: {SuccessCount} succeeded, {FailCount} failed",
            query.DryRun ? "preview" : "post",
            successCount,
            failCount);

        return new RssRandomPostResult
        {
            SelectedEntry = selectedEntry,
            PlatformResults = platformResults
        };
    }

    private SocialPost BuildSocialPost(BlogFeedEntry entry, RssRandomPostQuery query)
    {
        var hashtags = query.ExcludeTags.Count > 0
            ? entry.Tags
                .Where(t => !query.ExcludeTags.Any(et => et.Equals(t, StringComparison.OrdinalIgnoreCase)))
                .ToList()
            : entry.Tags;

        var header = string.IsNullOrWhiteSpace(query.Header) ? "" : $"{query.Header}\n";

        var media = RssPostMedia.Create(entry.Title, entry.CanonicalUrl, entry.HeroImageUrl, "From the archives", _cards, _logger);
        return new SocialPost
        {
            Source = "rss-random",
            EntryIdentity = ArchiveCooldown.Identity(query.FeedUrl, entry),
            Text = $"From the archives...\n\n{header}{entry.Title}\n{entry.CanonicalUrl}",
            Hashtags = hashtags,
            ImageUrls = media.Urls,
            Images = media.Images,
            TargetPlatforms = query.Platforms
        };
    }
}
