using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using FastEndpoints;
using FluentValidation;

namespace BarretApi.Api.Features.PostHistory;

public sealed class ListPostHistoryRequest
{
	[QueryParam] public string? Kind { get; set; }
	[QueryParam] public string? Source { get; set; }
	[QueryParam] public string? Platform { get; set; }
	[QueryParam] public string? Status { get; set; }
	[QueryParam] public string? JobName { get; set; }
	[QueryParam] public string? ScheduledPostId { get; set; }
	[QueryParam] public DateTimeOffset? From { get; set; }
	[QueryParam] public DateTimeOffset? To { get; set; }
	[QueryParam] public int PageSize { get; set; } = 25;
	[QueryParam] public string? ContinuationToken { get; set; }
}

public sealed class ListPostHistoryValidator : Validator<ListPostHistoryRequest>
{
	public ListPostHistoryValidator()
	{
		RuleFor(r => r.PageSize).InclusiveBetween(1, 100);
		RuleFor(r => r.ContinuationToken).Matches(PostHistoryDetails.IdPattern);
		RuleFor(r => r.Source).MaximumLength(64);
		RuleFor(r => r.JobName).MaximumLength(128);
		RuleFor(r => r.ScheduledPostId).MaximumLength(128);
		RuleFor(r => r.Kind).Matches("(?i)\\A(immediate|scheduled|automated)\\z");
		RuleFor(r => r.Platform).Matches("(?i)\\A(bluesky|mastodon|linkedin)\\z");
		RuleFor(r => r.Status).Matches("(?i)\\A(succeeded|partial|failed)\\z");
		RuleFor(r => r.To).GreaterThanOrEqualTo(r => r.From).When(r => r.From.HasValue && r.To.HasValue);
	}
}

public sealed record ListPostHistoryResponse(IReadOnlyList<PostHistoryDetails> Posts, string? ContinuationToken);

public sealed class ListPostHistoryEndpoint(IPostHistoryRepository repository)
	: Endpoint<ListPostHistoryRequest, ListPostHistoryResponse>
{
	private readonly IPostHistoryRepository _repository = repository;

	public override void Configure()
	{
		Get("/api/social-posts/history");
		Summary(s => s.Summary = "List publishing attempts and platform receipts, newest first");
	}

	public override async Task HandleAsync(ListPostHistoryRequest req, CancellationToken ct)
	{
		var query = new PostHistoryQuery
		{
			Kind = req.Kind,
			Source = req.Source,
			Platform = req.Platform,
			Status = req.Status,
			JobName = req.JobName,
			ScheduledPostId = req.ScheduledPostId,
			From = req.From,
			To = req.To,
			PageSize = req.PageSize,
			ContinuationToken = req.ContinuationToken
		};
		try
		{
			var page = await _repository.ListAsync(query, ct);
			await Send.OkAsync(new ListPostHistoryResponse(page.Posts, page.ContinuationToken), ct);
		}
		catch (ArgumentException)
		{
			AddError("Invalid history query or continuation token.");
			await Send.ErrorsAsync(400, ct);
		}
	}
}
