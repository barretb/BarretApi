using System.Collections.Concurrent;
using BarretApi.Core.Interfaces;

namespace BarretApi.Infrastructure.Services;

public sealed class InMemoryEmailRateLimiter(TimeProvider clock) : IEmailRateLimiter
{
	private readonly TimeProvider _clock = clock;
	private readonly ConcurrentDictionary<string, DateTimeOffset> _nextAllowed = new();

	public async Task<bool> TrySendAsync(string key, Func<CancellationToken, Task> sendAsync,
		CancellationToken cancellationToken = default, DateTimeOffset? suppressUntilUtc = null)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var next = _nextAllowed.GetOrAdd(key, DateTimeOffset.MinValue);
		if (_clock.GetUtcNow() < next || !_nextAllowed.TryUpdate(key, DateTimeOffset.MaxValue, next))
		{
			return false;
		}

		try
		{
			await sendAsync(cancellationToken);
			_nextAllowed[key] = suppressUntilUtc ?? _clock.GetUtcNow() + IEmailRateLimiter.Window;
			return true;
		}
		catch
		{
			_nextAllowed.TryRemove(key, out _);
			throw;
		}
	}
}
