using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using FastEndpoints;

namespace BarretApi.Api.Features.Jobs;

public sealed class SaveTemplateRequest
{
	public string Name { get; init; } = "";
	public PublishingTemplate? Template { get; init; }
}

public sealed class ListTemplatesEndpoint(PublishingGate gate) : EndpointWithoutRequest<Dictionary<string, PublishingTemplate>>
{
	private readonly PublishingGate _gate = gate;

	public override void Configure()
	{
		Get("/api/automation/templates");
	}

	public override async Task HandleAsync(CancellationToken ct)
	{
		await Send.OkAsync((await _gate.ReadAsync(ct)).Templates, ct);
	}
}

public sealed class SaveTemplateEndpoint(PublishingGate gate) : Endpoint<SaveTemplateRequest>
{
	private readonly PublishingGate _gate = gate;

	public override void Configure()
	{
		Put("/api/automation/templates/{Name}");
	}

	public override async Task HandleAsync(SaveTemplateRequest req, CancellationToken ct)
	{
		if (!PublishingTemplate.ValidName(req.Name) || req.Template is null || req.Template.Validate() is not null)
		{
			AddError(req.Template?.Validate() ?? "Supply a lowercase template slug and a template.");
			await Send.ErrorsAsync(400, ct);
			return;
		}
		try
		{
			await _gate.MergeTemplatesAsync(new() { [req.Name] = req.Template }, ct);
			await Send.NoContentAsync(ct);
		}
		catch (ArgumentException ex)
		{
			AddError(ex.Message);
			await Send.ErrorsAsync(400, ct);
		}
	}
}

public sealed class DeleteTemplateEndpoint(PublishingGate gate, IScheduledJobRepository jobs) : Endpoint<GetJobRequest>
{
	private readonly PublishingGate _gate = gate;
	private readonly IScheduledJobRepository _jobs = jobs;

	public override void Configure()
	{
		Delete("/api/automation/templates/{Name}");
	}

	public override async Task HandleAsync(GetJobRequest req, CancellationToken ct)
	{
		if ((await _jobs.GetAllAsync(ct)).Any(j => j.TemplateName == req.Name))
		{
			AddError("Remove this template from its recurring jobs first.");
			await Send.ErrorsAsync(409, ct);
			return;
		}
		await _gate.DeleteTemplateAsync(req.Name, ct);
		await Send.NoContentAsync(ct);
	}
}
