using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

public sealed class GitHubReleaseService(IGitHubReleaseReader reader, IGitHubReleaseClaims claims,
	SocialPostService posts, ISocialCardGenerator cards)
{
	private readonly IGitHubReleaseReader _reader = reader;
	private readonly IGitHubReleaseClaims _claims = claims;
	private readonly SocialPostService _posts = posts;
	private readonly ISocialCardGenerator _cards = cards;

	public async Task<GitHubReleaseResult> AnnounceAsync(GitHubReleaseCommand command, DateTimeOffset? monitorFromUtc,
		CancellationToken ct)
	{
		if (command.Validate(monitorFromUtc.HasValue) is { } error)
		{
			throw new ArgumentException(error, nameof(command));
		}

		var releases = await _reader.GetPublishedAsync(command.Repository, ct);
		var eligible = releases.Where(r => (command.IncludePrereleases || !r.Prerelease)
			&& (command.ReleaseId is null || r.Id == command.ReleaseId)
			&& (monitorFromUtc is null || r.PublishedAtUtc >= monitorFromUtc))
			.OrderBy(r => r.PublishedAtUtc).ThenBy(r => r.Id).ToList();
		if (eligible.Count == 0)
		{
			return new("NoRelease");
		}

		// Manual previews show the latest matching version, even if it was already announced.
		var selected = eligible[^1];
		if (monitorFromUtc.HasValue)
		{
			var claimed = await _claims.GetClaimedAsync(command.Repository, ct);
			foreach (var candidate in eligible.Where(r => !claimed.Contains(r.Id)))
			{
				var result = await DeliverAsync(command, candidate, ct);
				if (result.Status != "DuplicateUrl")
				{
					return result;
				}
			}
			return new("AlreadyClaimed");
		}
		return await DeliverAsync(command, selected, ct);
	}

	private async Task<GitHubReleaseResult> DeliverAsync(GitHubReleaseCommand command, GitHubRelease release, CancellationToken ct)
	{
		var post = GitHubReleaseComposer.Compose(command, release, _cards);
		if (command.DryRun)
		{
			return new("Preview", release, post.Text, await _posts.PreviewAsync(post, ct));
		}

		var targets = _posts.GetTargetPlatformNames(command.Platforms);
		if (targets.Count == 0 || command.Platforms.Except(targets, StringComparer.OrdinalIgnoreCase).Any())
		{
			return new("PlatformUnavailable", release);
		}

		// Confirm the job still owns its execution before consuming the release ID.
		var job = PostingJobScope.Current;
		if (job is not null && !await job.TryBeginAsync(release.Url, null, false, ct))
		{
			return new("DuplicateUrl", release);
		}
		if (!await _claims.TryClaimAsync(command.Repository, release.Id, ct))
		{
			if (job is not null)
			{
				await job.FinishAsync(false);
			}
			return new("AlreadyClaimed", release);
		}

		var results = await _posts.PostAsync(post, ct);
		var status = results.All(r => r.Success) ? "Published" : results.Any(r => r.Success) ? "Partial" : "Failed";
		return new(status, release, post.Text, results);
	}
}
