using System.Text.RegularExpressions;

namespace BarretApi.Core.Models;

public sealed record GitHubRelease(long Id, string Tag, string? Name, string? Notes, string Url,
	DateTimeOffset PublishedAtUtc, bool Prerelease);

public sealed class GitHubRepositoryMismatchException()
	: Exception("GitHub returned releases for another repository. Check the current owner/repo after a transfer or rename.");

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed partial record GitHubReleaseCommand
{
	public const string Source = "github-release";
	public string Repository { get; init; } = "";
	public bool IncludePrereleases { get; init; }
	public bool IncludeCard { get; init; } = true;
	public string? Template { get; init; }
	public string[] Platforms { get; init; } = [];
	public bool DryRun { get; init; }
	public long? ReleaseId { get; init; }

	[GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/(?!\.{1,2}\z)[A-Za-z0-9._-]{1,100}\z")]
	private static partial Regex RepositoryPattern();

	public static bool ValidRepository(string? name)
	{
		return name is not null && RepositoryPattern().IsMatch(name);
	}

	public string? Validate(bool scheduled)
	{
		if (!ValidRepository(Repository))
		{
			return "Specify a public GitHub repository as owner/repo.";
		}
		if (Platforms is null || Platforms.Any(p => p?.ToLowerInvariant() is not ("bluesky" or "mastodon" or "linkedin")))
		{
			return "Choose bluesky, mastodon or linkedin as platforms.";
		}
		if (scheduled && ReleaseId.HasValue)
		{
			return "Scheduled announcements discover new releases. Omit releaseId.";
		}
		if (ReleaseId <= 0 || (!scheduled && !DryRun && ReleaseId is null))
		{
			return "Preview the release and provide its positive releaseId to publish.";
		}
		if (Template is not null && (Template.Length > 1000 || !Template.Contains("{url}", StringComparison.Ordinal)
			|| Regex.IsMatch(Regex.Replace(Template, @"\{(repository|tag|name|summary|url|type)\}", ""), "[{}]")))
		{
			return "Use a template of up to 1000 characters containing {url}. Other fields are {repository}, {tag}, {name}, {summary} and {type}.";
		}
		return null;
	}
}

public sealed record GitHubReleaseResult(string Status, GitHubRelease? Release = null, string? Text = null,
	IReadOnlyList<PlatformPostResult>? Results = null);
