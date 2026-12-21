using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using BarretApi.Api.Features.LinkedInAuth;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace BarretApi.Api.Features.EmailRetry;

internal sealed record RetryTicket(string HistoryId, string Platform, bool RequiresVerification, bool Simulation);

public sealed class EmailRetryLinks(IDataProtectionProvider provider, IOptions<EmailOptions> options,
	TimeProvider clock, ILogger<EmailRetryLinks> logger, IOptions<LinkedInOptions> linkedIn) : IEmailRetryLinkFactory
{
	internal const string Route = "/api/notifications/retry";
	private readonly ITimeLimitedDataProtector _protector = provider
		.CreateProtector("BarretApi.EmailRetry.v1").ToTimeLimitedDataProtector();
	private readonly EmailOptions _options = options.Value;
	private readonly TimeProvider _clock = clock;
	private readonly ILogger<EmailRetryLinks> _logger = logger;
	private readonly LinkedInOptions _linkedIn = linkedIn.Value;

	public string? CreateLinkedInReconnect()
	{
		return _linkedIn.SupportsReconnect && GetOrigin() is { } origin
			? origin + LinkedInReconnectPageEndpoint.Route : null;
	}

	private string? GetOrigin()
	{
		if (!Uri.TryCreate(_options.RetryBaseUrl, UriKind.Absolute, out var origin)
			|| origin.Scheme != Uri.UriSchemeHttps || origin.UserInfo.Length != 0
			|| origin.PathAndQuery != "/" || origin.Fragment.Length != 0)
		{
			_logger.LogWarning("Invalid email link origin. Sending manual instructions only.");
			return null;
		}
		return origin.GetLeftPart(UriPartial.Authority);
	}

	public string? Create(string historyId, PlatformFailure failure, bool simulation)
	{
		if (failure.Next is not (FailureAction.Retry or FailureAction.Verify)
			|| failure.Platform is not ("bluesky" or "linkedin" or "mastodon")
			|| !Regex.IsMatch(historyId, PostHistoryDetails.IdPattern))
		{
			return null;
		}
		if (GetOrigin() is not { } origin)
		{
			return null;
		}

		try
		{
			var ticket = new RetryTicket(historyId, failure.Platform, failure.Next == FailureAction.Verify, simulation);
			var token = _protector.Protect(JsonSerializer.Serialize(ticket), _clock.GetUtcNow().AddHours(24));
			// The browser fragment stays out of HTTP request URLs and access logs.
			return $"{origin}{Route}#{token}";
		}
		catch (CryptographicException)
		{
			_logger.LogWarning("Could not protect the email retry link. Sending manual instructions only.");
			return null;
		}
	}

	internal RetryTicket? Read(string? token)
	{
		if (token is not { Length: > 0 and <= 2048 })
		{
			return null;
		}
		try
		{
			return JsonSerializer.Deserialize<RetryTicket>(_protector.Unprotect(token));
		}
		catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException)
		{
			return null;
		}
	}
}
