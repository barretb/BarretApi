using System.Security.Cryptography;
using FastEndpoints;
using Microsoft.AspNetCore.Cors;

namespace BarretApi.Api.Features.EmailRetry;

public sealed class EmailRetryPageEndpoint : EndpointWithoutRequest
{
	private static readonly string Template = LoadTemplate();

	public override void Configure()
	{
		Get(EmailRetryLinks.Route);
		AllowAnonymous();
		Options(b => b.WithMetadata(new DisableCorsAttribute()).ExcludeFromDescription());
	}

	public override async Task HandleAsync(CancellationToken ct)
	{
		var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
		var response = HttpContext.Response;
		response.Headers.CacheControl = "no-store";
		response.Headers["Referrer-Policy"] = "no-referrer";
		response.Headers.XContentTypeOptions = "nosniff";
		response.Headers.ContentSecurityPolicy = $"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; "
			+ "connect-src 'self'; img-src data:; base-uri 'none'; frame-ancestors 'none'; form-action 'none'";
		response.ContentType = "text/html; charset=utf-8";
		await response.WriteAsync(Template.Replace("__NONCE__", nonce), ct);
	}

	private static string LoadTemplate()
	{
		using var stream = typeof(EmailRetryPageEndpoint).Assembly
			.GetManifestResourceStream("BarretApi.Api.Features.EmailRetry.Retry.html")!;
		using var reader = new StreamReader(stream);
		return reader.ReadToEnd();
	}
}
