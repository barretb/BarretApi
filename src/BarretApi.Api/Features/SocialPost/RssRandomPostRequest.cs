namespace BarretApi.Api.Features.SocialPost;

public sealed class RssRandomPostRequest
{
	public Core.Models.FeedFilter? Filter { get; init; }
    public string? FeedUrl { get; init; }
    public List<string>? Platforms { get; init; }
    public List<string>? ExcludeTags { get; init; }
    public int? MaxAgeDays { get; init; }
    public int CooldownDays { get; init; } = Core.Models.RssRandomPostQuery.DefaultCooldownDays;
    public bool DryRun { get; init; }
    public string? Header { get; init; }
}
