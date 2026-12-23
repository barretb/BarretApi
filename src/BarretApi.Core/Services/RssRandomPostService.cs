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
		return await SelectArchiveAsync(query, null, cancellationToken)
			?? throw new InvalidOperationException("Feed returned no eligible entries.");
	}

	internal async Task<RssRandomPostResult?> SelectArchiveAsync(RssRandomPostQuery query,
		ArchiveAnniversary? anniversary, CancellationToken cancellationToken)
	{
        ArgumentOutOfRangeException.ThrowIfNegative(query.CooldownDays);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.CooldownDays, RssRandomPostQuery.MaximumCooldownDays);
        _logger.LogInformation("Fetching RSS feed from {FeedUrl}", query.FeedUrl);
        var entries = await _blogFeedReader.ReadEntriesAsync(query.FeedUrl, cancellationToken);
		var eligible = query.Filter is null ? entries.ToList() : entries.Where(query.Filter.Matches).ToList();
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

		if (anniversary is not null)
		{
			eligible = eligible.Where(anniversary.Matches).OrderByDescending(e => e.PublishedAtUtc)
				.ThenBy(e => e.CanonicalUrl, StringComparer.Ordinal).ToList();
		}

		if (eligible.Count == 0)
		{
			_logger.LogInformation("No eligible entries remain after archive filtering.");
			return null;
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
            return await SelectAsync(eligible, query, anniversary, cancellationToken);
        }
        finally
        {
            _selectionLock.Release();
        }
    }

    private async Task<RssRandomPostResult> SelectAsync(List<BlogFeedEntry> eligible, RssRandomPostQuery query,
		ArchiveAnniversary? anniversary, CancellationToken cancellationToken)
    {
		var selectedEntry = await ChooseAsync(eligible, anniversary is null, query.DryRun, cancellationToken);
        _logger.LogInformation(
            "Selected entry {EntryTitle} ({EntryUrl}) from {EligibleCount} eligible entries",
            selectedEntry.Title,
            selectedEntry.CanonicalUrl,
            eligible.Count);

        var socialPost = BuildSocialPost(selectedEntry, query, anniversary);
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
			Text = socialPost.Text,
            PlatformResults = platformResults
        };
    }

	private static async Task<BlogFeedEntry> ChooseAsync(List<BlogFeedEntry> eligible, bool random, bool dryRun, CancellationToken ct)
	{
		var job = dryRun ? null : PostingJobScope.Current;
		while (eligible.Count > 0)
		{
			var index = random ? Random.Shared.Next(eligible.Count) : 0;
			var entry = eligible[index];
			if (job is null || await job.TryBeginAsync(entry.CanonicalUrl, null, false, ct))
			{
				return entry;
			}
			eligible.RemoveAt(index);
		}
		throw new ArchiveCooldownException();
	}

    private SocialPost BuildSocialPost(BlogFeedEntry entry, RssRandomPostQuery query, ArchiveAnniversary? anniversary)
    {
        var hashtags = query.ExcludeTags.Count > 0
            ? entry.Tags
                .Where(t => !query.ExcludeTags.Any(et => et.Equals(t, StringComparison.OrdinalIgnoreCase)))
                .ToList()
            : entry.Tags;

        var header = string.IsNullOrWhiteSpace(query.Header) ? "" : $"{query.Header}\n";

		var heading = anniversary?.Heading(entry) ?? "From the archives...";
		var label = anniversary is null ? "From the archives" : $"On this day in {anniversary.PublishedDate(entry).Year}";
		var media = RssPostMedia.Create(entry.Title, entry.CanonicalUrl, entry.HeroImageUrl, label, _cards, _logger);
        return new SocialPost
        {
            Source = anniversary is null ? "rss-random" : OnThisDayCommand.Source,
            Fields = TemplateFields.FromEntry(entry),
			EntryIdentity = ArchiveCooldown.Identity(query.FeedUrl, entry),
            Text = $"{heading}\n\n{header}{entry.Title}\n{entry.CanonicalUrl}",
            Hashtags = hashtags,
            ImageUrls = media.Urls,
            Images = media.Images,
            TargetPlatforms = query.Platforms
        };
    }
}
