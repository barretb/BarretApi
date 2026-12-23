using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;

namespace BarretApi.Infrastructure.GitHub;

public sealed class GitHubActivityReader(HttpClient client, IGitHubReleaseReader releases) : IGitHubActivityReader
{
	private readonly HttpClient _client = client;
	private readonly IGitHubReleaseReader _releases = releases;

	public async Task<RepositoryActivity> ReadAsync(string repository, DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
	{
		if (!GitHubReleaseCommand.ValidRepository(repository))
		{
			throw new ArgumentException("Expected owner/repo.", nameof(repository));
		}
		var range = FormattableString.Invariant($"since={from.UtcDateTime:s}Z&until={until.AddSeconds(-1).UtcDateTime:s}Z");
		var commits = await GetAsync<Commit>($"repos/{repository}/commits?per_page=100&{range}", ct, emptyOk: true);
		var (merged, more) = await MergedPullsAsync(repository, from, until, ct);
		var releases = await _releases.GetPublishedAsync(repository, ct);
		var latest = releases.Where(r => !r.Prerelease && r.PublishedAtUtc >= from && r.PublishedAtUtc < until)
			.OrderByDescending(r => r.PublishedAtUtc).FirstOrDefault();
		return new(repository, commits.Count, merged, latest?.Tag, commits.Count == 100, more);
	}

	private async Task<(int Count, bool More)> MergedPullsAsync(string repository, DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
	{
		var merged = new HashSet<int>();
		for (var page = 1; page <= 3; page++)
		{
			var pulls = await GetAsync<Pull>($"repos/{repository}/pulls?state=closed&sort=updated&direction=desc&per_page=100&page={page}", ct);
			foreach (var pull in pulls.Where(p => p.MergedAt >= from && p.MergedAt < until))
			{
				merged.Add(pull.Number);
			}
			if (pulls.Count < 100 || pulls[^1].UpdatedAt < from)
			{
				return (merged.Count, false);
			}
		}
		return (merged.Count, true);
	}

	private async Task<List<T>> GetAsync<T>(string path, CancellationToken ct, bool emptyOk = false)
	{
		using var response = await _client.GetAsync(path, ct);
		if (emptyOk && response.StatusCode == HttpStatusCode.Conflict)
		{
			return [];
		}
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<List<T>>(ct) ?? throw new InvalidDataException("Invalid GitHub response.");
	}

	private sealed record Commit(string Sha);
	private sealed record Pull(int Number, [property: JsonPropertyName("merged_at")] DateTimeOffset? MergedAt,
		[property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt);
}
