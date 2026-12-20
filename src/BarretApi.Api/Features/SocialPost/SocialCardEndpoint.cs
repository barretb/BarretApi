using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using FastEndpoints;
using FluentValidation;

namespace BarretApi.Api.Features.SocialPost;

public sealed class SocialCardRequest
{
	public string Kind { get; init; } = "social";
	public string? Text { get; init; }
	public string? Attribution { get; init; }

	internal SocialCardCommand ToCommand(string? postText = null)
	{
		var text = string.IsNullOrWhiteSpace(Text) ? postText : Text;
		return new SocialCardCommand(text!.Trim(), Kind.Equals("quote", StringComparison.OrdinalIgnoreCase), Attribution?.Trim());
	}
}

internal sealed class SocialCardRules : AbstractValidator<SocialCardRequest>
{
	public SocialCardRules()
	{
		RuleFor(r => r.Kind).NotEmpty().Matches("(?i)\\A(social|quote)\\z");
		RuleFor(r => r.Text).MaximumLength(SocialCardCommand.TextLimit);
		RuleFor(r => r.Attribution).MaximumLength(SocialCardCommand.AttributionLimit)
			.Matches(@"\A[^\r\n]*\z");
	}
}

public sealed class SocialCardValidator : Validator<SocialCardRequest>
{
	public SocialCardValidator()
	{
		Include(new SocialCardRules());
		RuleFor(r => r.Text).NotEmpty();
	}
}

public sealed class SocialCardEndpoint(ISocialCardGenerator cards) : Endpoint<SocialCardRequest>
{
	private readonly ISocialCardGenerator _cards = cards;

	public override void Configure()
	{
		Post("/api/social-posts/cards");
		Summary(s => s.Summary = "Render a social or quote card as JPEG without publishing");
		Options(b => b.Produces(200, contentType: "image/jpeg"));
	}

	public override async Task HandleAsync(SocialCardRequest req, CancellationToken ct)
	{
		var card = _cards.Generate(req.ToCommand());
		var response = HttpContext.Response;
		response.Headers.CacheControl = "no-store";
		response.ContentType = card.ContentType;
		response.ContentLength = card.Content.Length;
		await response.Body.WriteAsync(card.Content, ct);
	}
}
