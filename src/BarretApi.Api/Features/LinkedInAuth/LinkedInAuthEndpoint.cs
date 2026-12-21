using BarretApi.Api.Auth;
using BarretApi.Core.Configuration;
using FastEndpoints;
using Microsoft.Extensions.Options;

namespace BarretApi.Api.Features.LinkedInAuth;

public sealed class LinkedInAuthEndpoint(IOptions<LinkedInOptions> options, OAuthStateService stateService)
	: EndpointWithoutRequest
{
	private readonly OAuthStateService _stateService = stateService;

	private readonly LinkedInOptions _options = options.Value;

	public override void Configure()
	{
		Get("/api/linkedin/auth");
		Summary(s =>
		{
			s.Summary = "Initiate LinkedIn OAuth flow";
			s.Description = "Call this URL with X-Api-Key from a browser session to start the LinkedIn OAuth flow. "
				+ "When called from an API client (non-browser), returns a JSON object with the authorization URL instead of redirecting.";
			s.ResponseExamples[200] = new { authUrl = "https://www.linkedin.com/oauth/v2/authorization?..." };
		});
	}

	public override async Task HandleAsync(CancellationToken ct)
	{
		var state = _stateService.Create(HttpContext, "linkedin");
		var authUrl = LinkedInOAuth.AuthorizationUrl(HttpContext.Request, _options, state);
		HttpContext.Response.Headers.CacheControl = "no-store";

		var accept = HttpContext.Request.Headers.Accept.ToString();
		if (accept.Contains("text/html", StringComparison.OrdinalIgnoreCase))
		{
			HttpContext.Response.Redirect(authUrl);
			await HttpContext.Response.CompleteAsync();
		}
		else
		{
			await Send.ResponseAsync(new { authUrl }, cancellation: ct);
		}
	}
}

internal static class LinkedInOAuth
{
	internal const string Reconnect = "linkedin-reconnect";

	internal static string AuthorizationUrl(HttpRequest request, LinkedInOptions options, string state)
	{
		return $"{options.OAuthBaseUrl}/oauth/v2/authorization"
			+ $"?response_type=code&client_id={Uri.EscapeDataString(options.ClientId)}"
			+ $"&redirect_uri={Uri.EscapeDataString(CallbackUrl(request))}"
			+ $"&state={state}&scope={Uri.EscapeDataString("openid profile w_member_social")}";
	}

	internal static string CallbackUrl(HttpRequest request)
	{
		return $"{request.Scheme}://{request.Host}/api/linkedin/auth/callback";
	}
}
