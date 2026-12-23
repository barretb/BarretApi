using System.Text.Json.Serialization;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using FastEndpoints;
using FluentValidation;

namespace BarretApi.Api.Features.Jobs;

public sealed record PublishingRulesResponse(PublishingRules Rules, DateTimeOffset? PausedUntilUtc,
	DateTimeOffset? LastPublicationUtc, string? HoldReason)
{
	internal static PublishingRulesResponse FromState(PublishingState state, DateTimeOffset now)
	{
		return new(state.Rules, state.PausedUntilUtc > now ? state.PausedUntilUtc : null,
			state.Last?.StartedUtc, state.HoldReason(now));
	}
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class SavePublishingRulesRequest
{
	public int? MinimumGapMinutes { get; init; }
	public int? DuplicateWindowDays { get; init; }
	public TimeOnly? QuietStart { get; init; }
	public TimeOnly? QuietEnd { get; init; }
	public string TimeZoneId { get; init; } = "UTC";

	internal PublishingRules ToRules()
	{
		return new(MinimumGapMinutes ?? 0, DuplicateWindowDays ?? 0, QuietStart, QuietEnd, TimeZoneId);
	}
}

public sealed class SavePublishingRulesValidator : Validator<SavePublishingRulesRequest>
{
	public SavePublishingRulesValidator()
	{
		RuleFor(x => x.MinimumGapMinutes).NotNull();
		RuleFor(x => x.DuplicateWindowDays).NotNull();
		RuleFor(x => x).Custom((request, context) =>
		{
			if (request.ToRules().Validate() is { } error)
			{
				context.AddFailure(error);
			}
		});
	}
}

public sealed class GetPublishingRulesEndpoint(PublishingGate gate, TimeProvider clock)
	: EndpointWithoutRequest<PublishingRulesResponse>
{
	private readonly PublishingGate _gate = gate;
	private readonly TimeProvider _clock = clock;

	public override void Configure()
	{
		Get("/api/automation/publishing-rules");
		Summary(s => s.Summary = "View automated publishing rules and the current hold");
	}

	public override async Task HandleAsync(CancellationToken ct)
	{
		var state = await _gate.ReadAsync(ct);
		await Send.OkAsync(PublishingRulesResponse.FromState(state, _clock.GetUtcNow()), ct);
	}
}

public sealed class SavePublishingRulesEndpoint(PublishingGate gate, TimeProvider clock)
	: Endpoint<SavePublishingRulesRequest, PublishingRulesResponse>
{
	private readonly PublishingGate _gate = gate;
	private readonly TimeProvider _clock = clock;

	public override void Configure()
	{
		Put("/api/automation/publishing-rules");
		Summary(s => s.Summary = "Replace automated publishing rules without changing the emergency pause");
	}

	public override async Task HandleAsync(SavePublishingRulesRequest req, CancellationToken ct)
	{
		var state = await _gate.SetRulesAsync(req.ToRules(), ct);
		await Send.OkAsync(PublishingRulesResponse.FromState(state, _clock.GetUtcNow()), ct);
	}
}

public sealed class PausePublishingRequest
{
	public int DurationMinutes { get; init; }
}

public sealed class PausePublishingValidator : Validator<PausePublishingRequest>
{
	public PausePublishingValidator()
	{
		RuleFor(r => r.DurationMinutes).InclusiveBetween(1, 43200);
	}
}

public sealed class PausePublishingEndpoint(PublishingGate gate, TimeProvider clock)
	: Endpoint<PausePublishingRequest, PublishingRulesResponse>
{
	private readonly PublishingGate _gate = gate;
	private readonly TimeProvider _clock = clock;

	public override void Configure()
	{
		Put("/api/automation/pause");
		Summary(s => s.Summary = "Pause new automated publications for up to 30 days");
	}

	public override async Task HandleAsync(PausePublishingRequest req, CancellationToken ct)
	{
		var state = await _gate.SetPauseAsync(req.DurationMinutes, ct);
		await Send.OkAsync(PublishingRulesResponse.FromState(state, _clock.GetUtcNow()), ct);
	}
}

public sealed class ResumePublishingEndpoint(PublishingGate gate, TimeProvider clock)
	: EndpointWithoutRequest<PublishingRulesResponse>
{
	private readonly PublishingGate _gate = gate;
	private readonly TimeProvider _clock = clock;

	public override void Configure()
	{
		Delete("/api/automation/pause");
		Summary(s => s.Summary = "Clear the emergency pause while retaining other publishing rules");
	}

	public override async Task HandleAsync(CancellationToken ct)
	{
		var state = await _gate.SetPauseAsync(0, ct);
		await Send.OkAsync(PublishingRulesResponse.FromState(state, _clock.GetUtcNow()), ct);
	}
}
