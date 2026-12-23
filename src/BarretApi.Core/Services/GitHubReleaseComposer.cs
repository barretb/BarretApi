using System.Globalization;
using System.Text.RegularExpressions;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

internal static partial class GitHubReleaseComposer
{
	private const string DefaultTemplate = "{type} · {repository} {tag}\n\n{summary}\n\n{url}";

	[GeneratedRegex(@"\{(repository|tag|name|summary|url|type)\}")]
	private static partial Regex Placeholder();

	[GeneratedRegex(@"!?\[([^\]]*)\]\([^)]+\)|https?://\S+|<[^>]*>|[\x60*_~]", RegexOptions.NonBacktracking)]
	private static partial Regex Markdown();

	public static SocialPost Compose(GitHubReleaseCommand command, GitHubRelease release, ISocialCardGenerator cards)
	{
		var name = string.IsNullOrWhiteSpace(release.Name) ? release.Tag : release.Name.Trim();
		var label = release.Prerelease ? "GitHub prerelease" : "GitHub release";
		var summary = Summarize(release.Notes);
		var text = Placeholder().Replace(command.Template ?? DefaultTemplate, match => match.Groups[1].Value switch
		{
			"repository" => command.Repository,
			"tag" => release.Tag,
			"name" => name,
			"type" => label,
			"summary" => summary.Length > 0 ? summary : name == release.Tag ? "" : name,
			"url" => release.Url,
			_ => throw new InvalidOperationException("Invalid release template.")
		});
		var heading = CardHeading(name, release.Tag);
		return new SocialPost
		{
			Source = GitHubReleaseCommand.Source,
			Fields = new(heading, release.Url, command.Repository, release.PublishedAtUtc),
			Text = Regex.Replace(text.Trim(), @"\n{3,}", "\n\n"),
			TargetPlatforms = command.Platforms,
			Images = command.IncludeCard ? [cards.Generate(new SocialCardCommand(
				Clip(heading, SocialCardCommand.TextLimit),
				Attribution: Clip(command.Repository, SocialCardCommand.AttributionLimit), Label: label))] : []
		};
	}

	private static string CardHeading(string name, string tag)
	{
		// A release called "Aspire 17.0.2" already includes the version from tag "v17.0.2".
		var version = tag.Length > 1 && tag[0] is 'v' or 'V' && char.IsAsciiDigit(tag[1]) ? tag[1..] : tag;
		return name.Contains(tag, StringComparison.OrdinalIgnoreCase)
			|| name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(version, StringComparer.OrdinalIgnoreCase)
			? name : $"{name} · {tag}";
	}

	private static string Summarize(string? notes)
	{
		if (string.IsNullOrWhiteSpace(notes))
		{
			return "";
		}

		notes = Regex.Replace(notes, @"<!--.*?(?:-->|\z)", "", RegexOptions.Singleline | RegexOptions.NonBacktracking);
		var highlights = new List<string>();
		var inCode = false;
		foreach (var raw in notes.ReplaceLineEndings("\n").Split('\n'))
		{
			var line = raw.Trim();
			if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
			{
				inCode = !inCode;
				continue;
			}
			if (inCode || line.StartsWith('#'))
			{
				continue;
			}

			var detail = Markdown().Replace(line.TrimStart('-', '*', '+', ' '), "$1").Trim();
			if (detail.StartsWith("Full Changelog", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			var credit = detail.IndexOf(" by @", StringComparison.OrdinalIgnoreCase);
			detail = (credit < 0 ? detail : detail[..credit]).Replace("@", "").Trim();
			if (detail.Length > 0)
			{
				highlights.Add(detail);
				if (highlights.Count == 2)
				{
					break;
				}
			}
		}
		return Clip(string.Join(" · ", highlights), 160);
	}

	private static string Clip(string value, int limit)
	{
		if (value.Length <= limit)
		{
			return value;
		}
		var end = StringInfo.ParseCombiningCharacters(value).Last(i => i < limit);
		var space = value.LastIndexOf(' ', end);
		return value[..(space > limit * 3 / 4 ? space : end)].TrimEnd() + "…";
	}
}
