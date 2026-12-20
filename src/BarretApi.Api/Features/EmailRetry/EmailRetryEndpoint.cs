using System.Text.Json;
using System.Text.Json.Serialization;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using FastEndpoints;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Http.Features;

namespace BarretApi.Api.Features.EmailRetry;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EmailRetryRequest(string Token, string Action, bool ConfirmNotPublished = false);

public sealed record EmailRetryResponse(string Message, string? Platform = null, string? HistoryId = null,
	bool RequiresVerification = false, bool Simulation = false, IReadOnlyList<RetryPreviewSegment>? Preview = null);

public sealed class EmailRetryEndpoint(EmailRetryLinks links, IHistoryRetryService retries)
	: EndpointWithoutRequest<EmailRetryResponse>
{
	private readonly EmailRetryLinks _links = links;
	private readonly IHistoryRetryService _retries = retries;

	public override void Configure()
	{
		Post(EmailRetryLinks.Route);
		// A purpose-specific email ticket is the only credential accepted here.
		AllowAnonymous();
		Options(b => b.WithMetadata(new DisableCorsAttribute()).ExcludeFromDescription());
	}

	public override async Task HandleAsync(CancellationToken ct)
	{
		HttpContext.Response.Headers.CacheControl = "no-store";
		var request = await ReadRequestAsync(ct);
		if (request is null || request.Action is not ("review" or "retry"))
		{
			await Send.ResponseAsync(new("Invalid retry request."), 400, ct);
			return;
		}
		if (_links.Read(request.Token) is not { } ticket)
		{
			await Send.ResponseAsync(new("The link is invalid or expired. Check posting history before retrying."), 410, ct);
			return;
		}
		if (request.Action == "review")
		{
			await ReviewAsync(ticket, ct);
			return;
		}
		await ConfirmAsync(request, ticket, ct);
	}

	private async Task ReviewAsync(RetryTicket ticket, CancellationToken ct)
	{
		var preview = ticket.Simulation
			? await SamplePreviewAsync(ct)
			: await _retries.PreviewAsync(ticket.HistoryId, ticket.Platform, ct);
		if (preview is not { Count: > 0 })
		{
			await Send.ResponseAsync(new("This delivery is no longer eligible or its preview could not be loaded. Check posting history before retrying."), 409, ct);
			return;
		}
		await Send.ResponseAsync(new("Review this delivery.", ticket.Platform, ticket.HistoryId,
			ticket.RequiresVerification, ticket.Simulation, preview), 200, ct);
	}

	private static async Task<IReadOnlyList<RetryPreviewSegment>> SamplePreviewAsync(CancellationToken ct)
	{
		var path = Path.Combine(AppContext.BaseDirectory, "images", "generic-background.jpg");
		var jpeg = await File.ReadAllBytesAsync(path, ct);
		const string sample = "Power Automate Tip of the Day\n\nGive each step a descriptive name so you can find it easily in run history.\n\n#PowerAutomate";
		return [new RetryPreviewSegment(sample, [new RetryPreviewImage(jpeg, "A close-up of code in a text editor.")])];
	}

	// Keep the credential and explicit action out of query strings and route binding.
	private async Task<EmailRetryRequest?> ReadRequestAsync(CancellationToken ct)
	{
		var request = HttpContext.Request;
		if (!request.HasJsonContentType() || request.QueryString.HasValue || request.ContentLength is > 4096
			|| request.Headers["Sec-Fetch-Site"].ToString() is not ("" or "same-origin"))
		{
			return null;
		}
		if (HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
		{
			limit.MaxRequestBodySize = 4096;
		}
		try
		{
			return await request.ReadFromJsonAsync<EmailRetryRequest>(ct);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private async Task ConfirmAsync(EmailRetryRequest request, RetryTicket ticket, CancellationToken ct)
	{
		if (ticket.RequiresVerification && !request.ConfirmNotPublished)
		{
			await Send.ResponseAsync(new("Check the account and confirm that the post is absent first."), 400, ct);
			return;
		}
		if (ticket.Simulation)
		{
			await Send.ResponseAsync(new("Preview complete. No posts were sent and no history was changed.", Simulation: true), 200, ct);
			return;
		}

		var command = new RetryHistoryCommand(ticket.HistoryId, [ticket.Platform], ticket.RequiresVerification);
		var result = await _retries.RetryAsync(command, ct);
		if (result.Post is not { } post)
		{
			await Send.ResponseAsync(new("This retry is no longer available. Check posting history and the platform."),
				result.Conflict is null ? 404 : 409, ct);
			return;
		}

		var success = post.Status == "Succeeded";
		var message = success ? "The platform accepted the post."
			: "Delivery was not confirmed. Check the platform and this new history entry before trying again.";
		await Send.ResponseAsync(new(message, ticket.Platform, post.Id), success ? 200 : 502, ct);
	}
}
