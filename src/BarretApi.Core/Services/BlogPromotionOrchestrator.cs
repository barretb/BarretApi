using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BarretApi.Core.Services;

public sealed class BlogPromotionOrchestrator(
    IBlogFeedReader blogFeedReader,
    IBlogPostPromotionRepository promotionRepository,
    SocialPostService socialPostService,
    IOptions<BlogPromotionOptions> blogPromotionOptions,
    ILogger<BlogPromotionOrchestrator> logger,
    IEmailNotificationService? emailNotificationService = null,
    ISocialCardGenerator? cards = null) : IBlogPromotionOrchestrator
{
    private readonly IBlogFeedReader _blogFeedReader = blogFeedReader;
    private readonly IBlogPostPromotionRepository _promotionRepository = promotionRepository;
    private readonly SocialPostService _socialPostService = socialPostService;
    private readonly BlogPromotionOptions _options = blogPromotionOptions.Value;
    private readonly ILogger<BlogPromotionOrchestrator> _logger = logger;
    private readonly IEmailNotificationService? _emailNotificationService = emailNotificationService;
    private readonly ISocialCardGenerator? _cards = cards;

    public async Task<PromotionRunSummary> RunAsync(
        string? feedUrl = null,
        string? header = null,
        int? recentDaysWindow = null,
        CancellationToken cancellationToken = default, FeedPolicy? policy = null)
    {
        ValidateOptions();
		if (policy?.Validate() is { } error)
		{
			throw new ArgumentException(error, nameof(policy));
		}

        var now = DateTimeOffset.UtcNow;
        var runId = now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
        var directFailures = new AutomatedPostFailures();
        var summary = new PromotionRunSummary
        {
            RunId = runId,
            StartedAtUtc = now,
            CompletedAtUtc = now
        };

        using var scope = _logger.BeginScope(new Dictionary<string, object>
        {
            ["PromotionRunId"] = runId
        });

        var effectiveFeedUrl = string.IsNullOrWhiteSpace(feedUrl) ? _options.FeedUrl : feedUrl;

        List<BlogFeedEntry> feedEntries;
        try
        {
            feedEntries = (await _blogFeedReader.ReadEntriesAsync(effectiveFeedUrl, cancellationToken)).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read RSS feed");
            summary.Failures.Add(new PromotionEntryFailure
            {
                EntryIdentity = "rss-feed",
                CanonicalUrl = effectiveFeedUrl,
                Phase = PromotionPhase.Initial,
                Platform = "rss-feed",
                ErrorCode = "RSS_FEED_READ_FAILED",
                ErrorMessage = ex.Message
            });
            summary.CompletedAtUtc = DateTimeOffset.UtcNow;
            return summary;
        }

        summary.EntriesEvaluated = feedEntries.Count;
		if (policy?.Filter is { } filter)
		{
			summary.EntriesFiltered = feedEntries.RemoveAll(e => !filter.Matches(e));
		}
		var feedEntriesByIdentity = feedEntries.DistinctBy(e => e.EntryIdentity).ToDictionary(e => e.EntryIdentity, StringComparer.Ordinal);
        summary.LastTwoBlogPosts.AddRange(
            feedEntries
                .OrderByDescending(e => e.PublishedAtUtc)
                .Take(2)
                .Select(e => new RecentBlogPostDetails
                {
                    EntryIdentity = e.EntryIdentity,
                    CanonicalUrl = e.CanonicalUrl,
                    Title = e.Title,
                    PublishedAtUtc = e.PublishedAtUtc
                }));

        var effectiveRecentDaysWindow = recentDaysWindow ?? _options.RecentDaysWindow;
        var cutoff = now.AddDays(-effectiveRecentDaysWindow);

        _logger.LogInformation(
            "Starting initial-post phase for {EntryCount} entries with cutoff {CutoffUtc}",
            feedEntries.Count,
            cutoff);

        foreach (var entry in feedEntries.OrderByDescending(e => e.PublishedAtUtc))
        {
			if (PostingJobScope.Current?.MorePending == true)
			{
				break;
			}
            if (entry.PublishedAtUtc < cutoff)
            {
                summary.EntriesSkippedOutsideWindow++;
                continue;
            }

            var existing = await _promotionRepository.GetByEntryIdentityAsync(entry.EntryIdentity, cancellationToken);
            if (existing?.InitialPostStatus is PostAttemptStatus.Succeeded or PostAttemptStatus.NeedsReview)
            {
                summary.EntriesSkippedAlreadyPosted++;
                continue;
            }

            var initialRecord = existing ?? new BlogPostPromotionRecord
            {
                EntryIdentity = entry.EntryIdentity,
                CanonicalUrl = entry.CanonicalUrl,
                Title = entry.Title,
                PublishedAtUtc = entry.PublishedAtUtc
            };

            initialRecord.CanonicalUrl = entry.CanonicalUrl;
            initialRecord.Title = entry.Title;
            initialRecord.PublishedAtUtc = entry.PublishedAtUtc;
            initialRecord.FeedUrl = effectiveFeedUrl;
            initialRecord.InitialPostAttemptedAtUtc = now;
            initialRecord.LastProcessedAtUtc = now;

            if (!await TryReserveAsync(initialRecord, PromotionPhase.Initial, cancellationToken))
            {
                summary.EntriesSkippedAlreadyPosted++;
                continue;
            }

            summary.NewPostsAttempted++;
            var media = RssPostMedia.Create(entry.Title, entry.CanonicalUrl, entry.HeroImageUrl, "New post", _cards, _logger);
            var initialResults = await _socialPostService.PostWithFailuresAsync(
                new SocialPost
                {
                    Source = "rss-promotion",
					Fields = TemplateFields.FromEntry(entry),
                    EntryIdentity = entry.EntryIdentity,
                    PromotionRunId = runId,
                    Text = BuildInitialPostText(entry, header),
                    Hashtags = entry.Tags,
                    ImageUrls = media.Urls,
                    Images = media.Images,
                    TargetPlatforms = []
                },
                directFailures,
                cancellationToken);

            var initialSucceeded = initialResults.Any(r => r.Success);
            initialRecord.InitialRunId = runId;
            initialRecord.InitialPostStatus = FinalStatus(initialResults);
            initialRecord.InitialPostSucceededAtUtc = initialSucceeded ? now : null;
            initialRecord.InitialPostResultCode = initialSucceeded ? "OK" : "INITIAL_POST_FAILED";

            if (initialSucceeded)
            {
                summary.NewPostsSucceeded++;
            }

            CaptureFailures(summary, entry, PromotionPhase.Initial, initialResults);
            await _promotionRepository.UpsertAsync(initialRecord, cancellationToken);
        }

        if ((policy?.EnableReminderPosts ?? _options.EnableReminderPosts) && PostingJobScope.Current?.MorePending != true)
        {
            _logger.LogInformation("Starting reminder-post phase");
            var reminderCutoff = now.AddHours(-(policy?.ReminderDelayHours ?? _options.ReminderDelayHours));
            var trackedRecords = await _promotionRepository.GetAllAsync(cancellationToken);

            foreach (var trackedRecord in trackedRecords)
            {
				if (PostingJobScope.Current?.MorePending == true)
				{
					break;
				}
                if (!string.Equals(trackedRecord.FeedUrl, effectiveFeedUrl, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

				// A filtered reminder requires current feed metadata to establish eligibility.
				if (policy?.Filter is not null && !feedEntriesByIdentity.ContainsKey(trackedRecord.EntryIdentity))
				{
					continue;
				}

                if (trackedRecord.InitialPostStatus != PostAttemptStatus.Succeeded)
                {
                    continue;
                }

                if (trackedRecord.ReminderPostStatus is PostAttemptStatus.Succeeded or PostAttemptStatus.NeedsReview)
                {
                    continue;
                }

                if (trackedRecord.InitialPostSucceededAtUtc is null)
                {
                    continue;
                }

                if (trackedRecord.InitialPostSucceededAtUtc.Value >= summary.StartedAtUtc)
                {
                    continue;
                }

                if (trackedRecord.InitialPostSucceededAtUtc.Value > reminderCutoff)
                {
                    continue;
                }

                trackedRecord.ReminderPostAttemptedAtUtc = now;
                trackedRecord.LastProcessedAtUtc = now;

                if (!await TryReserveAsync(trackedRecord, PromotionPhase.Reminder, cancellationToken))
                {
                    continue;
                }

                summary.ReminderPostsAttempted++;
                var media = RssPostMedia.Create(trackedRecord.Title, trackedRecord.CanonicalUrl,
                    feedEntriesByIdentity.GetValueOrDefault(trackedRecord.EntryIdentity)?.HeroImageUrl,
                    "In case you missed it", _cards, _logger);
                var reminderResults = await _socialPostService.PostWithFailuresAsync(
                    new SocialPost
                    {
                        Source = "rss-reminder",
						Fields = feedEntriesByIdentity.TryGetValue(trackedRecord.EntryIdentity, out var original)
							? TemplateFields.FromEntry(original) : new(trackedRecord.Title, trackedRecord.CanonicalUrl, "", trackedRecord.PublishedAtUtc),
                        EntryIdentity = trackedRecord.EntryIdentity,
                        PromotionRunId = runId,
                        Text = BuildReminderPostText(trackedRecord, header),
                        Hashtags = ResolveReminderTags(feedEntriesByIdentity, trackedRecord),
                        ImageUrls = media.Urls,
                        Images = media.Images,
                        TargetPlatforms = []
                    },
                    directFailures,
                    cancellationToken);

                var reminderSucceeded = reminderResults.Any(r => r.Success);
                trackedRecord.ReminderRunId = runId;
                trackedRecord.ReminderPostStatus = FinalStatus(reminderResults);
                trackedRecord.ReminderPostSucceededAtUtc = reminderSucceeded ? now : null;
                trackedRecord.ReminderPostResultCode = reminderSucceeded ? "OK" : "REMINDER_POST_FAILED";

                if (reminderSucceeded)
                {
                    summary.ReminderPostsSucceeded++;
                }

                CaptureFailures(summary, trackedRecord, PromotionPhase.Reminder, reminderResults);
                await _promotionRepository.UpsertAsync(trackedRecord, cancellationToken);
            }
        }

        summary.CompletedAtUtc = DateTimeOffset.UtcNow;

        await NotifyRunFailuresAsync(summary, directFailures, cancellationToken);

        return summary;
    }

    // An interrupted publish must not make the next feed poll send the same entry again.
    private async Task<bool> TryReserveAsync(BlogPostPromotionRecord record, PromotionPhase phase, CancellationToken ct)
    {
		var job = PostingJobScope.Current;
		if (job is not null && !await job.TryBeginAsync(record.CanonicalUrl, $"{record.FeedUrl}\n{record.EntryIdentity}",
			phase == PromotionPhase.Reminder, ct))
		{
			return false;
		}

        if (phase == PromotionPhase.Initial)
        {
            record.InitialRunId = null;
            record.InitialPostStatus = PostAttemptStatus.NeedsReview;
        }
        else
        {
            record.ReminderRunId = null;
            record.ReminderPostStatus = PostAttemptStatus.NeedsReview;
        }
		var claimed = await _promotionRepository.TryReserveAsync(record, ct);
		if (!claimed && job is not null)
		{
			await job.FinishAsync(false);
		}
		return claimed;
    }

    private static PostAttemptStatus FinalStatus(IReadOnlyList<PlatformPostResult> results)
    {
        if (results.Any(r => r.Success))
        {
            return PostAttemptStatus.Succeeded;
        }
        return results.Any(AutomatedDeliveryPolicy.RequiresReview)
            ? PostAttemptStatus.NeedsReview : PostAttemptStatus.Failed;
    }

    private async Task NotifyRunFailuresAsync(
        PromotionRunSummary summary,
        AutomatedPostFailures directFailures,
        CancellationToken cancellationToken)
    {
        if (PostingJobScope.Current is not null || _emailNotificationService is null || summary.Failures.Count == 0)
        {
            return;
        }

        var errorDetails = string.Join("\n\n", summary.Failures.Select(f =>
            $"Blog Post: {f.EntryIdentity}\nURL: {f.CanonicalUrl}\nPhase: {f.Phase}\nPlatform: {f.Platform}\nError Code: {f.ErrorCode}\nError Message: {f.ErrorMessage}"));

        var context = new Dictionary<string, string>
        {
            ["Run ID"] = summary.RunId,
            ["Started At"] = summary.StartedAtUtc.ToString("yyyy-MM-dd HH:mm:ss"),
            ["Entries Evaluated"] = summary.EntriesEvaluated.ToString(),
            ["New Posts Attempted"] = summary.NewPostsAttempted.ToString(),
            ["New Posts Succeeded"] = summary.NewPostsSucceeded.ToString(),
            ["Reminder Posts Attempted"] = summary.ReminderPostsAttempted.ToString(),
            ["Reminder Posts Succeeded"] = summary.ReminderPostsSucceeded.ToString(),
            ["Total Failures"] = summary.Failures.Count.ToString()
        };

        await _emailNotificationService.SendPostFailureNotificationAsync(
            "Blog Promotion",
            directFailures.BuildEmail(errorDetails),
            context,
            cancellationToken);
    }

    private void ValidateOptions()
    {
        _options.ThrowIfInvalid();
    }

    private static string BuildInitialPostText(BlogFeedEntry entry, string? header)
    {
        var baseText = $"{entry.Title}\n{entry.CanonicalUrl}";
        return string.IsNullOrWhiteSpace(header) ? baseText : $"{header}\n\n{baseText}";
    }

    private static string BuildReminderPostText(BlogPostPromotionRecord record, string? header)
    {
        var baseText = $"In case you missed it earlier...\n\n{record.Title}\n{record.CanonicalUrl}";
        return string.IsNullOrWhiteSpace(header) ? baseText : $"{header}\n\n{baseText}";
    }

    private static IReadOnlyList<string> ResolveReminderTags(
        IReadOnlyDictionary<string, BlogFeedEntry> feedEntriesByIdentity,
        BlogPostPromotionRecord trackedRecord)
    {
        if (feedEntriesByIdentity.TryGetValue(trackedRecord.EntryIdentity, out var entry))
        {
            return entry.Tags;
        }

        return [];
    }

    private static void CaptureFailures(
        PromotionRunSummary summary,
        BlogFeedEntry entry,
        PromotionPhase phase,
        IReadOnlyList<PlatformPostResult> results)
    {
        foreach (var failure in results.Where(r => !r.Success))
        {
            summary.Failures.Add(new PromotionEntryFailure
            {
                EntryIdentity = entry.EntryIdentity,
                CanonicalUrl = entry.CanonicalUrl,
                Phase = phase,
                Platform = failure.Platform,
                ErrorCode = failure.ErrorCode ?? "PLATFORM_ERROR",
                ErrorMessage = failure.ErrorMessage ?? "Platform post failed"
            });
        }
    }

    private static void CaptureFailures(
        PromotionRunSummary summary,
        BlogPostPromotionRecord record,
        PromotionPhase phase,
        IReadOnlyList<PlatformPostResult> results)
    {
        foreach (var failure in results.Where(r => !r.Success))
        {
            summary.Failures.Add(new PromotionEntryFailure
            {
                EntryIdentity = record.EntryIdentity,
                CanonicalUrl = record.CanonicalUrl,
                Phase = phase,
                Platform = failure.Platform,
                ErrorCode = failure.ErrorCode ?? "PLATFORM_ERROR",
                ErrorMessage = failure.ErrorMessage ?? "Platform post failed"
            });
        }
    }
}
