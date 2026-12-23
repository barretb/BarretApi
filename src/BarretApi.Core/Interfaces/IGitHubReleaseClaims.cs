namespace BarretApi.Core.Interfaces;

public interface IGitHubReleaseClaims
{
	Task<IReadOnlySet<long>> GetClaimedAsync(string repository, CancellationToken ct);
	Task<bool> TryClaimAsync(string repository, long releaseId, CancellationToken ct);
}
