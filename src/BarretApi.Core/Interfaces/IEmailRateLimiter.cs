namespace BarretApi.Core.Interfaces;

public interface IEmailRateLimiter
{
	static TimeSpan Window => TimeSpan.FromHours(4);

	/// <summary>
	/// Reserves a slot before calling the sender. Returns false when suppressed.
	/// The sender must throw if SMTP did not accept the message.
	/// </summary>
	Task<bool> TrySendAsync(string key, Func<CancellationToken, Task> sendAsync,
		CancellationToken cancellationToken = default, DateTimeOffset? suppressUntilUtc = null);
}
