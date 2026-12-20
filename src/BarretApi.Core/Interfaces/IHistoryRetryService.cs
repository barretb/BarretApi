using BarretApi.Core.Models;

namespace BarretApi.Core.Interfaces;

public interface IHistoryRetryService
{
	Task<IReadOnlyList<RetryPreviewSegment>?> PreviewAsync(string id, string platform, CancellationToken ct);
	Task<HistoryRetryResult> RetryAsync(RetryHistoryCommand command, CancellationToken ct);
}
