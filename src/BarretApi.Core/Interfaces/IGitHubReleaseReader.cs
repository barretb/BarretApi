using BarretApi.Core.Models;

namespace BarretApi.Core.Interfaces;

public interface IGitHubReleaseReader
{
	Task<IReadOnlyList<GitHubRelease>> GetPublishedAsync(string repository, CancellationToken ct);
}
