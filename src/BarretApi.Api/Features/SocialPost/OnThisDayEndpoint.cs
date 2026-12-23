using System.Text.Json.Serialization;
using System.Xml;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using FastEndpoints;
using FluentValidation;

namespace BarretApi.Api.Features.SocialPost;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class OnThisDayRequest
{
	public FeedFilter? Filter { get; init; }
	public string? FeedUrl { get; init; }
	public string TimeZoneId { get; init; } = "America/New_York";
	public DateOnly? PreviewDate { get; init; }
	public string[] Platforms { get; init; } = [];
	public string[] ExcludeTags { get; init; } = [];
	public int CooldownDays { get; init; } = RssRandomPostQuery.DefaultCooldownDays;
	public bool DryRun { get; init; } = true;

	internal OnThisDayCommand ToCommand()
	{
		return new()
		{
			FeedUrl = FeedUrl,
			Filter = Filter,
			Platforms = Platforms,
			ExcludeTags = ExcludeTags,
			CooldownDays = CooldownDays,
			DryRun = DryRun
		};
	}
}

public sealed class OnThisDayValidator : Validator<OnThisDayRequest>
{
	public OnThisDayValidator()
	{
		RuleFor(r => r.TimeZoneId).Must(id => !string.IsNullOrWhiteSpace(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id, out _))
			.WithMessage("Specify a valid time zone ID.");
		RuleFor(r => r.PreviewDate).Null().When(r => !r.DryRun)
			.WithMessage("Omit previewDate to publish for today's date.");
		RuleFor(r => r).Custom((request, context) =>
		{
			if (request.ToCommand().Validate() is { } error)
			{
				context.AddFailure(error);
			}
		});
	}
}

public sealed record OnThisDayResponse(string Status, bool DryRun, DateOnly Date, string TimeZoneId,
	DateOnly? PublishedDate, string? SelectedTitle, string? SelectedUrl, string? Text, IReadOnlyList<PlatformResult> Results);

public sealed class OnThisDayEndpoint(OnThisDayService service) : Endpoint<OnThisDayRequest, OnThisDayResponse>
{
	private readonly OnThisDayService _service = service;

	public override void Configure()
	{
		Post("/api/social-posts/on-this-day");
		Summary(s =>
		{
			s.Summary = "Preview or publish an article from this date in an earlier year";
			s.Description = "Defaults to preview in Eastern time. Set dryRun to false to publish today's match.";
			s.Responses[200] = "Preview, publication or a normal skip when no eligible article is available.";
			s.Responses[207] = "Some platforms failed.";
			s.Responses[422] = "A requested platform is unavailable.";
			s.Responses[502] = "Could not read the feed or all platforms failed.";
		});
	}

	public override async Task HandleAsync(OnThisDayRequest req, CancellationToken ct)
	{
		OnThisDayResult result;
		try
		{
			result = await _service.RunAsync(req.ToCommand(), TimeZoneInfo.FindSystemTimeZoneById(req.TimeZoneId),
				req.PreviewDate, ct);
		}
		catch (Exception ex) when (ex is HttpRequestException or XmlException or InvalidDataException
			|| (ex is OperationCanceledException && !ct.IsCancellationRequested))
		{
			AddError("Could not retrieve or parse the archive feed.");
			await Send.ErrorsAsync(502, ct);
			return;
		}

		var code = result.Status switch
		{
			"PlatformUnavailable" => 422,
			"Partial" => 207,
			"Failed" => 502,
			_ => 200
		};
		var article = result.Post?.SelectedEntry;
		var platforms = CreateSocialPostEndpoint.BuildImmediateResponse(result.Post?.PlatformResults ?? [], req.DryRun).Results;
		await Send.ResponseAsync(new OnThisDayResponse(result.Status, req.DryRun, result.Date, req.TimeZoneId,
			result.PublishedDate, article?.Title, article?.CanonicalUrl, result.Post?.Text, platforms), code, ct);
	}
}
