using BarretApi.Core.Models;

namespace BarretApi.Core.Interfaces;

public interface IHistoryRetryService
{
	Task<HistoryRetryResult> RetryAsync(RetryHistoryCommand command, CancellationToken ct);
}
