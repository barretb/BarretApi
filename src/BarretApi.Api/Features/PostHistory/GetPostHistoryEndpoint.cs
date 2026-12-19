using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using FastEndpoints;
using FluentValidation;

namespace BarretApi.Api.Features.PostHistory;

public sealed class GetPostHistoryRequest
{
	public string Id { get; set; } = string.Empty;
}

public sealed class GetPostHistoryValidator : Validator<GetPostHistoryRequest>
{
	public GetPostHistoryValidator()
	{
		RuleFor(r => r.Id).NotEmpty().Matches(PostHistoryDetails.IdPattern);
	}
}

public sealed record GetPostHistoryResponse(PostHistoryDetails Post);

public sealed class GetPostHistoryEndpoint(IPostHistoryRepository repository)
	: Endpoint<GetPostHistoryRequest, GetPostHistoryResponse>
{
	private readonly IPostHistoryRepository _repository = repository;

	public override void Configure()
	{
		Get("/api/social-posts/history/{Id}");
		Summary(s => s.Summary = "Get a publishing attempt with per-platform and thread results");
	}

	public override async Task HandleAsync(GetPostHistoryRequest req, CancellationToken ct)
	{
		var post = await _repository.GetAsync(Route<string>("Id")!, ct);
		if (post is null)
		{
			await Send.NotFoundAsync(ct);
			return;
		}

		await Send.OkAsync(new GetPostHistoryResponse(post), ct);
	}
}
