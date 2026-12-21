using System.Net;
using System.Net.Http.Json;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Infrastructure.LinkedIn.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BarretApi.Infrastructure.LinkedIn;

public sealed class LinkedInTokenProvider(
	HttpClient httpClient,
	IOptions<LinkedInOptions> options,
	ILinkedInTokenStore tokenStore,
	ILogger<LinkedInTokenProvider> logger)
{
	private readonly HttpClient _httpClient = httpClient;
	private readonly LinkedInOptions _options = options.Value;
	private readonly ILinkedInTokenStore _tokenStore = tokenStore;
	private readonly ILogger<LinkedInTokenProvider> _logger = logger;
	private readonly SemaphoreSlim _refreshLock = new(1, 1);
	private LinkedInTokenRecord? _cached;

	// Serialize callbacks with automatic refresh so an in-flight refresh cannot overwrite a reconnect.
	public async Task<bool> SaveAuthorizationAsync(LinkedInTokenRecord record, bool reconnect, CancellationToken ct)
	{
		await _refreshLock.WaitAsync(ct);
		try
		{
			if (reconnect && await _tokenStore.GetTokensAsync(ct) is null)
			{
				return false;
			}

			await _tokenStore.SaveTokensAsync(record, ct);
			_cached = record;
			return true;
		}
		finally
		{
			_refreshLock.Release();
		}
	}

	public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
	{
		await _refreshLock.WaitAsync(cancellationToken);
		try
		{
			if (_cached is null || _cached.AccessTokenExpiresAtUtc <= DateTimeOffset.UtcNow.AddMinutes(2))
			{
				// Another instance may already have renewed this authorization.
				var stored = await _tokenStore.GetTokensAsync(cancellationToken)
					?? throw new InvalidOperationException("No LinkedIn tokens found. Complete LinkedIn setup first.");
				_cached = stored.AccessTokenExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(2)
					? stored : await RefreshAsync(stored, cancellationToken);
			}
			return _cached.AccessToken;
		}
		finally
		{
			_refreshLock.Release();
		}
	}

	private async Task<LinkedInTokenRecord> RefreshAsync(LinkedInTokenRecord stored, CancellationToken ct)
	{
		if (string.IsNullOrWhiteSpace(stored.RefreshToken))
		{
			throw new PlatformAuthenticationException("LinkedIn access expired. Visit /api/linkedin/reconnect.");
		}

		var response = await RefreshTokenAsync(stored.RefreshToken, ct);
		if (string.IsNullOrWhiteSpace(response.AccessToken))
		{
			throw new InvalidOperationException("LinkedIn token response did not include an access token.");
		}

		var now = DateTimeOffset.UtcNow;
		var updated = new LinkedInTokenRecord
		{
			AccessToken = response.AccessToken,
			RefreshToken = string.IsNullOrWhiteSpace(response.RefreshToken) ? stored.RefreshToken : response.RefreshToken,
			AccessTokenExpiresAtUtc = now.AddSeconds(response.ExpiresIn > 0 ? response.ExpiresIn : 3600),
			RefreshTokenExpiresAtUtc = response.RefreshTokenExpiresIn > 0
				? now.AddSeconds(response.RefreshTokenExpiresIn) : stored.RefreshTokenExpiresAtUtc,
			UpdatedAtUtc = now
		};
		await _tokenStore.SaveTokensAsync(updated, ct);
		_logger.LogInformation("LinkedIn tokens refreshed and persisted to store");
		return updated;
	}

	private async Task<LinkedInAccessTokenResponse> RefreshTokenAsync(string refreshToken, CancellationToken ct)
	{
		using var content = new FormUrlEncodedContent(new Dictionary<string, string>
		{
			["grant_type"] = "refresh_token",
			["refresh_token"] = refreshToken,
			["client_id"] = _options.ClientId,
			["client_secret"] = _options.ClientSecret
		});
		using var response = await _httpClient.PostAsync("/oauth/v2/accessToken", content, ct);
		if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
		{
			throw new PlatformAuthenticationException("LinkedIn token refresh was denied. Visit /api/linkedin/reconnect.");
		}

		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<LinkedInAccessTokenResponse>(ct)
			?? throw new InvalidOperationException("LinkedIn token refresh returned an unreadable response.");
	}
}
