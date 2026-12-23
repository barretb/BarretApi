using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

public sealed class SourcePostService(IGitHubActivityReader github, IEarthObservatoryReader nasa,
	ISourcePublicationClaims claims, SocialPostService posts, TimeProvider clock)
{
	private readonly IGitHubActivityReader _github = github;
	private readonly IEarthObservatoryReader _nasa = nasa;
	private readonly ISourcePublicationClaims _claims = claims;
	private readonly SocialPostService _posts = posts;
	private readonly TimeProvider _clock = clock;

	private sealed record Item(string Identity, SocialPost Post, string? ArticleUrl = null);

	public async Task<SourcePostResult> RunAsync(string source, SourcePostCommand command, string? expectedKey, CancellationToken ct)
	{
		if (command.Validate(source) is { } error)
		{
			throw new ArgumentException(error, nameof(command));
		}
		var targets = _posts.GetTargetPlatformNames(command.Platforms);
		if (targets.Count == 0 || command.Platforms.Except(targets, StringComparer.OrdinalIgnoreCase).Any())
		{
			return new("PlatformUnavailable");
		}
		var item = source == SourcePostCommand.Nasa ? await EarthAsync(ct) : await RoundupAsync(command.Repositories, ct);
		if (item is null)
		{
			return new("NoActivity");
		}
		var post = item.Post with { TargetPlatforms = command.Platforms };
		var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.Identity)));
		if (command.DryRun)
		{
			var preview = await _posts.PreviewAsync(post, ct);
			return new(preview.All(r => r.Success) ? "Preview" : "PreviewFailed", key, post.Text, preview);
		}
		var job = PostingJobScope.Current;
		if (job is null && !string.Equals(expectedKey, key, StringComparison.OrdinalIgnoreCase))
		{
			return new("PreviewChanged");
		}
		if (job is not null && !await job.TryBeginAsync(item.ArticleUrl, null, false, ct))
		{
			return new("DuplicateUrl", key);
		}
		if (!await _claims.TryClaimAsync(source, key, ct))
		{
			if (job is not null)
			{
				await job.FinishAsync(false);
			}
			return new("AlreadyClaimed", key);
		}

		var results = await _posts.PostAsync(post, ct);
		var status = results.All(r => r.Success) ? "Published" : results.Any(r => r.Success) ? "Partial" : "Failed";
		return new(status, key, post.Text, results);
	}

	private async Task<Item> EarthAsync(CancellationToken ct)
	{
		var image = await _nasa.LatestAsync(ct);
		var summary = Clip(image.Summary, 180);
		var post = new SocialPost
		{
			Source = SourcePostCommand.Nasa,
			Text = $"NASA Earth Observatory · {image.Title}\n\n{summary}\n{image.Article}",
			AutoThread = true,
			Fields = new(image.Title, image.Article, "NASA Earth Observatory", image.Published),
			ImageUrls = [new ImageUrl { Url = image.Image.Url, AltText = Clip(image.Image.AltText, 500), MaxDownloadBytes = 15 * 1024 * 1024 }]
		};
		return new(image.Article, post, image.Article);
	}

	private static string Clip(string text, int length)
	{
		var elements = new StringInfo(text);
		return elements.LengthInTextElements > length ? elements.SubstringByTextElements(0, length - 1) + "…" : text;
	}

	private async Task<Item?> RoundupAsync(string[] repositories, CancellationToken ct)
	{
		var today = _clock.GetUtcNow().UtcDateTime.Date;
		DateTimeOffset until = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
		var from = until.AddDays(-7);
		var heading = FormattableString.Invariant($"GitHub weekly roundup · {from:MMM d} – {until.AddDays(-1):MMM d, yyyy}");
		var lines = new List<string>();
		foreach (var repo in repositories.Order(StringComparer.OrdinalIgnoreCase))
		{
			var activity = await _github.ReadAsync(repo, from, until, ct);
			if (activity.Commits == 0 && activity.MergedPulls == 0 && activity.Release is null)
			{
				continue;
			}
			var commits = Count(activity.Commits, activity.MoreCommits, "commit");
			var pulls = Count(activity.MergedPulls, activity.MorePulls, "merged PR");
			var release = activity.Release is null ? "" : $" · released {Clip(activity.Release, 60)}";
			lines.Add($"{repo} · {commits} · {pulls}{release}\nhttps://github.com/{repo}");
		}
		if (lines.Count == 0)
		{
			return null;
		}
		var identity = $"{from:yyyy-MM-dd}/" + string.Join(",", repositories.Order(StringComparer.OrdinalIgnoreCase)).ToLowerInvariant();
		return new(identity, new SocialPost
		{
			Source = SourcePostCommand.GitHub,
			Text = heading + "\n\n" + string.Join("\n\n", lines),
			AutoThread = true,
			Fields = new(heading, $"https://github.com/{repositories[0]}", "GitHub", from)
		});
	}

	private static string Count(int value, bool more, string unit)
	{
		return $"{value}{(more ? "+" : "")} {unit}{(value == 1 && !more ? "" : "s")}";
	}
}
