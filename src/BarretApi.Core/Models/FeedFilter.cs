using System.Text.Json.Serialization;

namespace BarretApi.Core.Models;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FeedFilter
{
	public string[] IncludeKeywords { get; init; } = [];
	public string[] ExcludeKeywords { get; init; } = [];
	public string[] IncludeAuthors { get; init; } = [];
	public string[] ExcludeAuthors { get; init; } = [];
	public string[] IncludeCategories { get; init; } = [];
	public string[] ExcludeCategories { get; init; } = [];

	public string? Validate()
	{
		foreach (var list in new[] { IncludeKeywords, ExcludeKeywords, IncludeAuthors, ExcludeAuthors, IncludeCategories, ExcludeCategories })
		{
			if (list is null || list.Length > 50 || list.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 160))
			{
				return "Supply at most 50 nonblank strings of up to 160 characters in each feed filter.";
			}
		}
		return null;
	}

	public bool Matches(BlogFeedEntry entry)
	{
		bool Keyword(string term)
		{
			return entry.Title.Contains(term.Trim(), StringComparison.OrdinalIgnoreCase)
				|| entry.Summary?.Contains(term.Trim(), StringComparison.OrdinalIgnoreCase) == true;
		}

		bool Author(string term)
		{
			return entry.Authors.Contains(term.Trim(), StringComparer.OrdinalIgnoreCase);
		}

		bool Category(string term)
		{
			return entry.Categories.Contains(term.Trim(), StringComparer.OrdinalIgnoreCase)
				|| entry.Tags.Contains(term.Trim(), StringComparer.OrdinalIgnoreCase);
		}

		return Allows(IncludeKeywords, ExcludeKeywords, Keyword) && Allows(IncludeAuthors, ExcludeAuthors, Author)
			&& Allows(IncludeCategories, ExcludeCategories, Category);
	}

	private static bool Allows(string[] include, string[] exclude, Func<string, bool> matches)
	{
		return !exclude.Any(matches) && (include.Length == 0 || include.Any(matches));
	}
}

public sealed record FeedPolicy(FeedFilter? Filter = null, bool? EnableReminderPosts = null, int? ReminderDelayHours = null)
{
	public string? Validate()
	{
		return ReminderDelayHours is < 1 or > 8760 ? "Set reminderDelayHours between 1 and 8760." : Filter?.Validate();
	}

	public static FeedPolicy? Create(FeedFilter? filter, bool? enabled, int? delay)
	{
		return filter is null && enabled is null && delay is null ? null : new(filter, enabled, delay);
	}
}
