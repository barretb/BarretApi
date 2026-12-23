using System.Text.Json.Serialization;

namespace BarretApi.Core.Models;

public sealed record RepositoryActivity(string Repository, int Commits, int MergedPulls, string? Release,
	bool MoreCommits, bool MorePulls);

public sealed record EarthImage(string Title, string Article, string Summary, DateTimeOffset Published, ImageUrl Image);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SourcePostCommand
{
	public const string GitHub = "github-roundup";
	public const string Nasa = "earth-observatory";
	public string[] Repositories { get; init; } = [];
	public string[] Platforms { get; init; } = [];
	public bool DryRun { get; init; }

	public string? Validate(string source)
	{
		if (Platforms is null || Platforms.Any(p => p?.ToLowerInvariant() is not ("bluesky" or "mastodon" or "linkedin")))
		{
			return "Choose bluesky, mastodon or linkedin.";
		}
		if (Repositories is null || (source == GitHub && (Repositories.Length is < 1 or > 5 ||
			Repositories.Any(r => !GitHubReleaseCommand.ValidRepository(r)) ||
			Repositories.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Repositories.Length)))
		{
			return "Specify one to five distinct public repositories in owner/repo form.";
		}
		if (source == Nasa && Repositories.Length > 0)
		{
			return "Omit repositories for Earth Observatory.";
		}
		return source is GitHub or Nasa ? null : "Unknown publishing source.";
	}
}

public sealed record SourcePostResult(string Status, string? Key = null, string? Text = null,
	IReadOnlyList<PlatformPostResult>? Results = null);
