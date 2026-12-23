namespace BarretApi.Api.Features.SocialPost;

public sealed class TriggerRssPromotionRequest
{
	public Core.Models.FeedFilter? Filter { get; init; }
	public bool? EnableReminderPosts { get; init; }
	public int? ReminderDelayHours { get; init; }
	internal Core.Models.FeedPolicy? Policy => Core.Models.FeedPolicy.Create(Filter, EnableReminderPosts, ReminderDelayHours);
    public string? FeedUrl { get; init; }
    public string? Header { get; init; }
    public int? RecentDaysWindow { get; init; }
}
