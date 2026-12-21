using System.Net.Http.Headers;
using BarretApi.Api.Auth;
using BarretApi.Core.Configuration;
using BarretApi.Core.Models;
using BarretApi.Infrastructure.LinkedIn;
using BarretApi.Infrastructure.LinkedIn.Models;
using FastEndpoints;
using Microsoft.Extensions.Options;

namespace BarretApi.Api.Features.LinkedInAuth;

public sealed class LinkedInAuthCallbackRequest
{
	[QueryParam]
	public string? Code { get; init; }

	[QueryParam]
	public string? State { get; init; }

	[QueryParam]
	public string? Error { get; init; }

	[QueryParam, BindFrom("error_description")]
	public string? ErrorDescription { get; init; }
}

public sealed class LinkedInAuthCallbackResponse
{
	public bool Success { get; init; }
	public string? Message { get; init; }
}

public sealed class LinkedInAuthCallbackEndpoint(
	IHttpClientFactory httpClientFactory,
	IOptions<LinkedInOptions> options,
	LinkedInTokenProvider tokenProvider,
	ILogger<LinkedInAuthCallbackEndpoint> logger,
	OAuthStateService stateService)
	: Endpoint<LinkedInAuthCallbackRequest, LinkedInAuthCallbackResponse>
{
	private readonly IHttpClientFactory _httpClientFactory = httpClientFactory;
	private readonly LinkedInOptions _options = options.Value;
	private readonly LinkedInTokenProvider _tokenProvider = tokenProvider;
	private readonly ILogger<LinkedInAuthCallbackEndpoint> _logger = logger;
	private readonly OAuthStateService _stateService = stateService;

	public override void Configure()
	{
		Get("/api/linkedin/auth/callback");
		AllowAnonymous();
		Summary(s =>
		{
			s.Summary = "LinkedIn OAuth callback";
			s.Description = "Receives the authorization code from LinkedIn, exchanges it for access and refresh tokens, and persists them to the token store.";
		});
	}

	public override async Task HandleAsync(LinkedInAuthCallbackRequest req, CancellationToken ct)
	{
		HttpContext.Response.Headers.CacheControl = "no-store";
		HttpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
		// Only server-side state can select the API-key-initiated setup flow.
		var reconnect = _stateService.TryConsume(HttpContext, LinkedInOAuth.Reconnect, req.State);
		if (!reconnect && !_stateService.TryConsume(HttpContext, "linkedin", req.State))
		{
			var browser = HttpContext.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase);
			await RespondAsync(browser, 400, "Sign-in expired", "Invalid or expired OAuth state. Restart authorization.", ct);
			return;
		}

		if (!string.IsNullOrWhiteSpace(req.Error) || string.IsNullOrWhiteSpace(req.Code))
		{
			var message = reconnect ? "Sign-in was cancelled or incomplete. Your stored credentials haven’t changed."
				: !string.IsNullOrWhiteSpace(req.Error) ? $"LinkedIn authorization denied: {req.ErrorDescription ?? req.Error}"
				: "No authorization code received from LinkedIn.";
			await RespondAsync(reconnect, 400, "Authorization incomplete", message, ct);
			return;
		}

		await AuthorizeAsync(req.Code, reconnect, ct);
	}

	private async Task AuthorizeAsync(string code, bool reconnect, CancellationToken ct)
	{
		try
		{
			var tokens = await ExchangeCodeAsync(code, LinkedInOAuth.CallbackUrl(HttpContext.Request), ct);
			if (string.IsNullOrWhiteSpace(tokens.AccessToken))
			{
				throw new InvalidOperationException("LinkedIn token exchange did not return an access token.");
			}

			if (reconnect && !await IsConfiguredAuthorAsync(tokens.AccessToken, ct))
			{
				await RespondAsync(true, 403, "Account didn’t match",
					"Sign in with the LinkedIn account configured for posting. Your stored credentials haven’t changed.", ct);
				return;
			}

			if (!await _tokenProvider.SaveAuthorizationAsync(CreateRecord(tokens), reconnect, ct))
			{
				await RespondAsync(true, 409, "Initial setup required",
					"Complete the API-key-protected LinkedIn setup before reconnecting.", ct);
				return;
			}
		}
		catch (Exception ex) when (!ct.IsCancellationRequested)
		{
			_logger.LogError("LinkedIn authorization failed ({ErrorType})", ex.GetType().Name);
			await RespondAsync(reconnect, 502, "Couldn’t reconnect LinkedIn",
				reconnect ? "BarretApi couldn’t complete authorization. Please try again." : $"Token exchange failed: {ex.Message}", ct);
			return;
		}

		_logger.LogInformation("LinkedIn OAuth tokens acquired and saved to token store");
		await RespondAsync(reconnect, 200, "LinkedIn reconnected",
			reconnect ? "Your new credentials are saved. You can close this tab and review any failed posts."
				: "LinkedIn authorization successful. Tokens have been saved.", ct);
	}

	private async Task RespondAsync(bool html, int status, string title, string message, CancellationToken ct)
	{
		if (html)
		{
			await ReconnectPage.WriteAsync(HttpContext.Response, status, title, message, ct);
			return;
		}

		await Send.ResponseAsync(new LinkedInAuthCallbackResponse { Success = status == 200, Message = message }, status, ct);
	}

	private async Task<bool> IsConfiguredAuthorAsync(string accessToken, CancellationToken ct)
	{
		if (!_options.SupportsReconnect)
		{
			return false;
		}

		using var client = _httpClientFactory.CreateClient("LinkedInOAuth");
		using var request = new HttpRequestMessage(System.Net.Http.HttpMethod.Get, $"{_options.ApiBaseUrl}/v2/userinfo");
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
		using var response = await client.SendAsync(request, ct);
		response.EnsureSuccessStatusCode();
		var profile = await response.Content.ReadFromJsonAsync<MemberProfile>(ct);
		return !string.IsNullOrWhiteSpace(profile?.Sub)
			&& string.Equals(_options.AuthorUrn, $"urn:li:person:{profile.Sub}", StringComparison.Ordinal);
	}

	private sealed record MemberProfile(string? Sub);

	private static LinkedInTokenRecord CreateRecord(LinkedInAccessTokenResponse tokens)
	{
		var now = DateTimeOffset.UtcNow;
		return new LinkedInTokenRecord
		{
			AccessToken = tokens.AccessToken!,
			RefreshToken = tokens.RefreshToken ?? string.Empty,
			AccessTokenExpiresAtUtc = now.AddSeconds(tokens.ExpiresIn > 0 ? tokens.ExpiresIn : 3600),
			RefreshTokenExpiresAtUtc = tokens.RefreshTokenExpiresIn > 0
				? now.AddSeconds(tokens.RefreshTokenExpiresIn) : now.AddDays(365),
			UpdatedAtUtc = now
		};
	}

	private async Task<LinkedInAccessTokenResponse> ExchangeCodeAsync(
		string code,
		string redirectUri,
		CancellationToken cancellationToken)
	{
		using var httpClient = _httpClientFactory.CreateClient("LinkedInOAuth");

		var form = new Dictionary<string, string>
		{
			["grant_type"] = "authorization_code",
			["code"] = code,
			["redirect_uri"] = redirectUri,
			["client_id"] = _options.ClientId,
			["client_secret"] = _options.ClientSecret
		};

		using var content = new FormUrlEncodedContent(form);
		using var response = await httpClient.PostAsync("/oauth/v2/accessToken", content, cancellationToken);

		if (!response.IsSuccessStatusCode)
		{
			var errorBody = await response.Content.ReadFromJsonAsync<LinkedInErrorResponse>(cancellationToken);
			var message = errorBody?.ErrorDescription ?? errorBody?.Message ?? $"HTTP {(int)response.StatusCode}";
			throw new InvalidOperationException($"LinkedIn token exchange failed: {message}");
		}

		return await response.Content.ReadFromJsonAsync<LinkedInAccessTokenResponse>(cancellationToken)
			?? throw new InvalidOperationException("LinkedIn token exchange returned an unreadable response.");
	}
}
