using BarretApi.Core.Services;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace BarretApi.Api.Scheduling;

public sealed class SchedulerHealthCheck(SchedulerMonitor monitor) : IHealthCheck
{
	private readonly SchedulerMonitor _monitor = monitor;

	public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
	{
		return Task.FromResult(_monitor.Stalled ? HealthCheckResult.Unhealthy("Scheduler heartbeat overdue.") : HealthCheckResult.Healthy());
	}
}
