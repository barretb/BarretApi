using System.Text.Json.Serialization;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using FastEndpoints;
using FluentValidation;

namespace BarretApi.Api.Features.PostHistory;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class RetryPostHistoryRequest
{
	public string Id { get; set; } = string.Empty;
	public string[] Platforms { get; set; } = [];
	public bool ConfirmNotPublished { get; set; }
}

public sealed class RetryPostHistoryValidator : Validator<RetryPostHistoryRequest>
{
	public RetryPostHistoryValidator()
	{
		RuleFor(r => r.Id).NotEmpty().Matches(PostHistoryDetails.IdPattern);
		RuleFor(r => r.Platforms).NotEmpty()
			.Must(p => p is { Length: <= 3 } && p.Distinct(StringComparer.OrdinalIgnoreCase).Count() == p.Length)
			.WithMessage("Choose one to three distinct platforms.");
		RuleForEach(r => r.Platforms).NotEmpty().Matches("(?i)\\A(bluesky|mastodon|linkedin)\\z");
	}
}

public sealed record RetryPostHistoryResponse(PostHistoryDetails Post);

public sealed class RetryPostHistoryEndpoint(IHistoryRetryService service)
	: Endpoint<RetryPostHistoryRequest, RetryPostHistoryResponse>
{
	private readonly IHistoryRetryService _service = service;

	public override void Configure()
	{
		Post("/api/social-posts/history/{Id}/retry");
		Summary(s =>
		{
			s.Summary = "Retry selected failed deliveries using the original post";
			s.Responses[207] = "Some selected platforms failed.";
			s.Responses[409] = "Delivery is unsafe, unavailable or already claimed.";
			s.Responses[502] = "All retried platforms failed.";
		});
	}

	public override async Task HandleAsync(RetryPostHistoryRequest req, CancellationToken ct)
	{
		var result = await _service.RetryAsync(new RetryHistoryCommand(Route<string>("Id")!, req.Platforms,
			req.ConfirmNotPublished), ct);
		if (result.Conflict is { } message)
		{
			AddError(message);
			await Send.ErrorsAsync(409, ct);
			return;
		}
		if (result.Post is null)
		{
			await Send.NotFoundAsync(ct);
			return;
		}

		var status = result.Post.Status switch { "Succeeded" => 200, "Partial" => 207, _ => 502 };
		await Send.ResponseAsync(new RetryPostHistoryResponse(result.Post), status, ct);
	}
}
