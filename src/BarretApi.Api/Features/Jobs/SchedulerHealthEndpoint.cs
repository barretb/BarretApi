using BarretApi.Core.Services;
using FastEndpoints;

namespace BarretApi.Api.Features.Jobs;

public sealed record SchedulerHealthResponse(bool Enabled, DateTimeOffset? LastSuccessfulTickUtc, IReadOnlyList<SchedulerIssue> Issues);

public sealed class SchedulerHealthEndpoint(SchedulerMonitor monitor) : EndpointWithoutRequest<SchedulerHealthResponse>
{
	private readonly SchedulerMonitor _monitor = monitor;

	public override void Configure()
	{
		Get("/api/monitoring/scheduler");
		Summary(s => s.Summary = "Inspect scheduler heartbeat and jobs needing attention");
	}

	public override async Task HandleAsync(CancellationToken ct)
	{
		var issues = await _monitor.InspectAsync(ct);
		await Send.OkAsync(new SchedulerHealthResponse(_monitor.Enabled, _monitor.LastTickUtc, issues), ct);
	}
}
