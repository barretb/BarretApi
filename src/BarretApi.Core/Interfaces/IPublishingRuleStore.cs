using BarretApi.Core.Models;

namespace BarretApi.Core.Interfaces;

public interface IPublishingRuleStore
{
	Task<PublishingState> ReadAsync(CancellationToken ct);
	Task<PublishedLink?> FindAsync(string key, CancellationToken ct);

	// Compare the state version and commit the state and optional link together.
	// A key without a replacement removes the link.
	Task<bool> TrySaveAsync(PublishingState state, string? key, PublishedLink? replacement, CancellationToken ct);
}
