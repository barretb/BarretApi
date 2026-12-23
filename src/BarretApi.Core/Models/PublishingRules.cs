namespace BarretApi.Core.Models;

public sealed record PublishingRules(int MinimumGapMinutes = 0, int DuplicateWindowDays = 0,
	TimeOnly? QuietStart = null, TimeOnly? QuietEnd = null, string TimeZoneId = "UTC")
{
	public string? Validate()
	{
		if (MinimumGapMinutes is < 0 or > 1440 || DuplicateWindowDays is < 0 or > 365)
		{
			return "Set a gap of 0–1440 minutes and a duplicate window of 0–365 days.";
		}
		if (QuietStart.HasValue != QuietEnd.HasValue || (QuietStart.HasValue && QuietStart == QuietEnd))
		{
			return "Specify two distinct quiet hours boundaries or omit both.";
		}
		if (string.IsNullOrWhiteSpace(TimeZoneId) || !TimeZoneInfo.TryFindSystemTimeZoneById(TimeZoneId, out _))
		{
			return "Specify a valid time zone ID.";
		}
		return null;
	}
}

public sealed record PublishingSlot(string Id, DateTimeOffset StartedUtc);
public sealed record PublishedLink(string Key, string? Origin, PublishingSlot Slot);
public sealed record PublishingState(PublishingRules Rules, DateTimeOffset? PausedUntilUtc = null,
	PublishingSlot? Last = null, string? Version = null)
{
	public Dictionary<string, PublishingTemplate> Templates { get; init; } = [];

	public string? HoldReason(DateTimeOffset now)
	{
		if (PausedUntilUtc > now)
		{
			return "Paused";
		}
		if (Rules.QuietStart is { } start && Rules.QuietEnd is { } end)
		{
			var local = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(Rules.TimeZoneId));
			if (TimeOnly.FromDateTime(local.DateTime).IsBetween(start, end))
			{
				return "QuietHours";
			}
		}
		return Rules.MinimumGapMinutes > 0 && Last?.StartedUtc.AddMinutes(Rules.MinimumGapMinutes) > now
			? "Spacing" : null;
	}
}
