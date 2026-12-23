using System.Text.Json.Serialization;

namespace BarretApi.Core.Models;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OnThisDayCommand
{
	public const string Source = "on-this-day";
	public FeedFilter? Filter { get; init; }
	public string? FeedUrl { get; init; }
	public string[] Platforms { get; init; } = [];
	public string[] ExcludeTags { get; init; } = [];
	public int CooldownDays { get; init; } = RssRandomPostQuery.DefaultCooldownDays;
	public bool DryRun { get; init; }

	public string? Validate()
	{
		if (FeedUrl is not null && (!Uri.TryCreate(FeedUrl, UriKind.Absolute, out var uri)
			|| uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0))
		{
			return "Supply an absolute HTTPS feed URL without credentials or omit feedUrl.";
		}
		if (Platforms is null || Platforms.Any(p => p?.ToLowerInvariant() is not ("bluesky" or "mastodon" or "linkedin")))
		{
			return "Choose bluesky, mastodon or linkedin as platforms.";
		}
		if (ExcludeTags is null || ExcludeTags.Any(string.IsNullOrWhiteSpace))
		{
			return "Use non-empty strings for excluded tags.";
		}
		if (CooldownDays is < 0 or > RssRandomPostQuery.MaximumCooldownDays)
		{
			return $"Set cooldownDays between 0 and {RssRandomPostQuery.MaximumCooldownDays}.";
		}
		return Filter?.Validate();
	}
}

public sealed record OnThisDayResult(string Status, DateOnly Date, DateOnly? PublishedDate = null,
	RssRandomPostResult? Post = null);
