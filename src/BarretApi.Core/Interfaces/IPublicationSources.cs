using BarretApi.Core.Models;

namespace BarretApi.Core.Interfaces;

public interface IGitHubActivityReader
{
	Task<RepositoryActivity> ReadAsync(string repository, DateTimeOffset from, DateTimeOffset until, CancellationToken ct);
}

public interface IEarthObservatoryReader
{
	Task<EarthImage> LatestAsync(CancellationToken ct);
}

public interface ISourcePublicationClaims
{
	Task<bool> TryClaimAsync(string source, string key, CancellationToken ct);
}
