using BarretApi.Core.Configuration;
using BarretApi.Core.Models;
using Microsoft.Extensions.Options;

namespace BarretApi.Core.Services;

internal sealed record ArchiveAnniversary(DateOnly Date, TimeZoneInfo Zone)
{
	public DateOnly PublishedDate(BlogFeedEntry entry)
	{
		return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(entry.PublishedAtUtc, Zone).DateTime);
	}

	public bool Matches(BlogFeedEntry entry)
	{
		var published = PublishedDate(entry);
		return entry.HasPublicationDate && entry.PublishedAtUtc != default && published.Year < Date.Year
			&& published.Month == Date.Month && published.Day == Date.Day;
	}

	public string Heading(BlogFeedEntry entry)
	{
		var year = PublishedDate(entry).Year;
		var years = Date.Year - year;
		return $"On this day in {year} ({years} {(years == 1 ? "year" : "years")} ago)";
	}
}

public sealed class OnThisDayService(RssRandomPostService archive, SocialPostService posts,
	IOptions<BlogPromotionOptions> options, TimeProvider clock)
{
	private readonly RssRandomPostService _archive = archive;
	private readonly SocialPostService _posts = posts;
	private readonly string _feed = options.Value.FeedUrl;
	private readonly TimeProvider _clock = clock;

	public async Task<OnThisDayResult> RunAsync(OnThisDayCommand command, TimeZoneInfo zone,
		DateOnly? previewDate, CancellationToken ct)
	{
		if (command.Validate() is { } error)
		{
			throw new ArgumentException(error, nameof(command));
		}
		if (previewDate.HasValue && !command.DryRun)
		{
			throw new ArgumentException("Only previews may override the date.", nameof(previewDate));
		}

		var date = previewDate ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_clock.GetUtcNow(), zone).DateTime);
		var anniversary = new ArchiveAnniversary(date, zone);
		var targets = _posts.GetTargetPlatformNames(command.Platforms);
		if (targets.Count == 0 || command.Platforms.Except(targets, StringComparer.OrdinalIgnoreCase).Any())
		{
			return new("PlatformUnavailable", date);
		}

		var query = new RssRandomPostQuery
		{
			FeedUrl = command.FeedUrl ?? _feed,
			Filter = command.Filter,
			Platforms = command.Platforms,
			ExcludeTags = command.ExcludeTags,
			CooldownDays = command.CooldownDays,
			DryRun = command.DryRun
		};
		try
		{
			var post = await _archive.SelectArchiveAsync(query, anniversary, ct);
			if (post is null)
			{
				return new("NoMatch", date);
			}
			var results = post.PlatformResults;
			var status = results.Any(r => r.Success) ? "Partial" : "Failed";
			if (results.Count > 0 && results.All(r => r.Success))
			{
				status = command.DryRun ? "Preview" : "Published";
			}
			return new(status, date, anniversary.PublishedDate(post.SelectedEntry), post);
		}
		catch (ArchiveCooldownException)
		{
			return new("Cooldown", date);
		}
	}
}
