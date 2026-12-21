using System.Net;
using System.Security.Cryptography;
using BarretApi.Api.Auth;
using BarretApi.Core.Configuration;
using FastEndpoints;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace BarretApi.Api.Features.LinkedInAuth;

public sealed class LinkedInReconnectPageEndpoint(IOptions<LinkedInOptions> options) : EndpointWithoutRequest
{
	internal const string Route = "/api/linkedin/reconnect";
	private readonly LinkedInOptions _options = options.Value;

	public override void Configure()
	{
		Get(Route);
		AllowAnonymous();
		Options(b => b.WithMetadata(new DisableCorsAttribute()).ExcludeFromDescription());
	}

	public override async Task HandleAsync(CancellationToken ct)
	{
		if (!HttpContext.Request.IsHttps || !_options.SupportsReconnect)
		{
			await ReconnectPage.WriteAsync(HttpContext.Response, 400, "Reconnect unavailable",
				"Use the HTTPS reconnect page for a personal LinkedIn account.", ct);
			return;
		}

		await ReconnectPage.WriteAsync(HttpContext.Response, 200, "Renew posting access",
			"Sign in to the LinkedIn account you use with BarretApi and approve access within 10 minutes.", ct,
			new Uri(_options.OAuthBaseUrl).GetLeftPart(UriPartial.Authority));
	}
}

public sealed class LinkedInReconnectEndpoint(IOptions<LinkedInOptions> options, OAuthStateService stateService)
	: EndpointWithoutRequest
{
	private readonly LinkedInOptions _options = options.Value;
	private readonly OAuthStateService _stateService = stateService;

	internal static void ConfigureRateLimit(RateLimiterOptions options)
	{
		options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
		options.AddFixedWindowLimiter(LinkedInOAuth.Reconnect, limiter =>
		{
			limiter.PermitLimit = 10;
			limiter.Window = TimeSpan.FromMinutes(1);
		});
	}

	public override void Configure()
	{
		Post(LinkedInReconnectPageEndpoint.Route);
		AllowAnonymous();
		Options(b => b.WithMetadata(new DisableCorsAttribute()).RequireRateLimiting(LinkedInOAuth.Reconnect)
			.ExcludeFromDescription());
	}

	public override async Task HandleAsync(CancellationToken ct)
	{
		var request = HttpContext.Request;
		var response = HttpContext.Response;
		if (!request.IsHttps || !_options.SupportsReconnect
			|| !string.Equals(request.Headers.Origin, $"https://{request.Host}", StringComparison.OrdinalIgnoreCase)
			|| request.Headers["Sec-Fetch-Site"].ToString() is not ("" or "same-origin"))
		{
			await ReconnectPage.WriteAsync(response, 403, "Couldn’t start sign-in",
				"Open the reconnect page in your browser and try again.", ct);
			return;
		}

		var state = _stateService.Create(HttpContext, LinkedInOAuth.Reconnect);
		response.Headers.CacheControl = "no-store";
		response.Headers.Location = LinkedInOAuth.AuthorizationUrl(request, _options, state);
		response.StatusCode = StatusCodes.Status303SeeOther;
		await response.StartAsync(ct);
	}
}

internal static class ReconnectPage
{
	internal static async Task WriteAsync(HttpResponse response, int status, string title, string message,
		CancellationToken ct, string? loginOrigin = null)
	{
		var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
		response.StatusCode = status;
		response.ContentType = "text/html; charset=utf-8";
		response.Headers.CacheControl = "no-store";
		response.Headers["Referrer-Policy"] = loginOrigin is null ? "no-referrer" : "same-origin";
		response.Headers.XContentTypeOptions = "nosniff";
		response.Headers.ContentSecurityPolicy = $"default-src 'none'; style-src 'nonce-{nonce}'; "
			+ $"base-uri 'none'; frame-ancestors 'none'; form-action 'self' {loginOrigin}";
		var route = LinkedInReconnectPageEndpoint.Route;
		var action = loginOrigin is not null
			? $"""<form method="post" action="{route}"><button type="submit">Reconnect LinkedIn</button></form>"""
			: status >= 400 ? $"""<a href="{route}">Return to reconnect</a>""" : string.Empty;
		await response.WriteAsync($$"""
			<!doctype html>
			<html lang="en">
			<head>
				<meta charset="utf-8">
				<meta name="viewport" content="width=device-width, initial-scale=1">
				<title>{{WebUtility.HtmlEncode(title)}} · BarretApi</title>
				<style nonce="{{nonce}}">
					* { box-sizing: border-box }
					body { margin: 0; padding: 1rem; min-height: 100svh; display: grid; place-items: center;
						background: #eef3f7; color: #203449; font: 1rem/1.55 system-ui,sans-serif }
					main { width: min(100%, 28rem); background: white; border-radius: 16px; overflow: hidden;
						box-shadow: 0 12px 40px #112b4214 }
					header, section { padding: clamp(1.25rem,5vw,2rem) }
					header { background: #112b42; border-top: 5px solid #2dd4bf; color: #99f6e4;
						font-size: .8rem; font-weight: 700; letter-spacing: .1em }
					h1 { color: white; margin: .6rem 0 0; font-size: 1.65rem; line-height: 1.2; letter-spacing: normal }
					p { margin: 0 }
					button, a { display: block; width: 100%; margin-top: 1.4rem; border: none; border-radius: 8px;
						padding: .85rem; background: #065f56; color: white; font: inherit; font-weight: 650;
						text-align: center; text-decoration: none; cursor: pointer }
					button:hover, a:hover { background: #084b44 }
					:focus-visible { outline: 3px solid #0284c7; outline-offset: 3px }
					footer { border-top: 1px solid #dbe4ec; padding: 1rem; text-align: center; font-size: .85rem; color: #465d73 }
				</style>
			</head>
			<body>
				<main>
					<header>BARRETAPI &nbsp; / &nbsp; LINKEDIN<h1>{{WebUtility.HtmlEncode(title)}}</h1></header>
					<section><p>{{WebUtility.HtmlEncode(message)}}</p>{{action}}</section>
					<footer>Reconnecting won’t publish or retry any posts.</footer>
				</main>
			</body>
			</html>
			""", ct);
	}
}
