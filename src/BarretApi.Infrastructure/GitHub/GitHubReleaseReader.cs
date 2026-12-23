using System.Net.Http.Json;
using System.Text.Json.Serialization;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;

namespace BarretApi.Infrastructure.GitHub;

// Public access keeps private releases out of the publishing pipeline even when OAuth has repo scope.
public sealed class GitHubReleaseReader(HttpClient httpClient) : IGitHubReleaseReader
{
	private readonly HttpClient _client = httpClient;

	public async Task<IReadOnlyList<GitHubRelease>> GetPublishedAsync(string repository, CancellationToken ct)
	{
		if (!GitHubReleaseCommand.ValidRepository(repository))
		{
			throw new ArgumentException("Invalid GitHub repository.", nameof(repository));
		}

		using var response = await _client.GetAsync($"repos/{repository}/releases?per_page=100", ct);
		response.EnsureSuccessStatusCode();
		var items = await response.Content.ReadFromJsonAsync<List<ReleaseDto>>(ct)
			?? throw new InvalidDataException("GitHub returned an empty release response.");
		var releases = new List<GitHubRelease>();
		foreach (var item in items)
		{
			if (item.Draft || item.PublishedAt is not { } published)
			{
				continue;
			}
			if (item.Id <= 0 || string.IsNullOrWhiteSpace(item.Tag) || !Uri.TryCreate(item.Url, UriKind.Absolute, out var link)
				|| !link.AbsoluteUri.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
			{
				throw new InvalidDataException("GitHub returned an invalid release.");
			}
			if (!link.AbsolutePath.StartsWith($"/{repository}/releases/tag/", StringComparison.OrdinalIgnoreCase))
			{
				throw new GitHubRepositoryMismatchException();
			}

			releases.Add(new GitHubRelease(item.Id, item.Tag, item.Name, item.Body, link.AbsoluteUri,
				published.ToUniversalTime(), item.Prerelease));
		}
		return releases;
	}

	private sealed record ReleaseDto(long Id, [property: JsonPropertyName("tag_name")] string? Tag,
		string? Name, string? Body, [property: JsonPropertyName("html_url")] string? Url,
		[property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt, bool Draft, bool Prerelease);
}
