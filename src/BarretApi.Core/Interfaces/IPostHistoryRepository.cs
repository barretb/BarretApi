using BarretApi.Core.Models;

namespace BarretApi.Core.Interfaces;

public interface IPostHistoryRepository
{
	Task AddAsync(PostHistoryDetails post, CancellationToken cancellationToken);
	Task<bool> TryClaimRetryAsync(PostHistoryDetails post, IReadOnlyList<string> platforms, CancellationToken cancellationToken);
	Task<PostHistoryDetails?> GetAsync(string id, CancellationToken cancellationToken);
	Task<PostHistoryPage> ListAsync(PostHistoryQuery query, CancellationToken cancellationToken);
}
