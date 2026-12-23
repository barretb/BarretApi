using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

public sealed class LinkedInExpiryMonitor(ILinkedInTokenStore store, IEmailNotificationService email, TimeProvider clock)
{
	private readonly ILinkedInTokenStore _store = store;
	private readonly IEmailNotificationService _email = email;
	private readonly TimeProvider _clock = clock;

	public async Task CheckAsync(CancellationToken ct)
	{
		var tokens = await _store.GetTokensAsync(ct);
		if (tokens is null)
		{
			return;
		}

		var now = _clock.GetUtcNow();
		var expiry = !string.IsNullOrWhiteSpace(tokens.RefreshToken) && tokens.RefreshTokenExpiresAtUtc > tokens.AccessTokenExpiresAtUtc
			? tokens.RefreshTokenExpiresAtUtc : tokens.AccessTokenExpiresAtUtc;
		var remaining = expiry - now;
		if (remaining <= TimeSpan.Zero || remaining > TimeSpan.FromDays(7))
		{
			return;
		}

		var window = remaining <= TimeSpan.FromDays(1) ? "24 hours" : "7 days";
		var report = new EmailReport($"BarretApi — LinkedIn authorization expires within {window}",
			[new ReportSection("Reconnect LinkedIn", [
				$"Current authorization expires on {expiry:yyyy-MM-dd HH:mm} UTC.",
				"Authorize the configured LinkedIn account again to keep scheduled posts running. If the button is unavailable, use the LinkedIn authorization endpoint."
			])], ReconnectLinkedIn: true);
		await _email.SendReportAsync($"linkedin-expiry:{expiry.UtcTicks}:{window}", _ => Task.FromResult(report), expiry, ct);
	}
}
