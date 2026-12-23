namespace BarretApi.Core.Models;

/// <summary>
/// Query parameters for selecting and posting a random RSS feed entry.
/// </summary>
public sealed class RssRandomPostQuery
{
    public const int DefaultCooldownDays = 180;
    public const int MaximumCooldownDays = 36500;
    public int CooldownDays { get; init; } = DefaultCooldownDays;
	public FeedFilter? Filter { get; init; }
    public bool DryRun { get; init; }
    public required string FeedUrl { get; init; }
    public IReadOnlyList<string> Platforms { get; init; } = [];
    public IReadOnlyList<string> ExcludeTags { get; init; } = [];
    public int? MaxAgeDays { get; init; }
    public string? Header { get; init; }
}
