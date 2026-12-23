using BarretApi.Core.Configuration;
using BarretApi.Core.Services;
using Microsoft.Extensions.Options;

namespace BarretApi.Api.Scheduling;

public sealed class MonitoringHostedService(SchedulerMonitor scheduler, LinkedInExpiryMonitor linkedIn,
	ActivityDigest digest, IOptions<EmailOptions> email, TimeProvider clock, ILogger<MonitoringHostedService> logger) : BackgroundService
{
	private readonly SchedulerMonitor _scheduler = scheduler;
	private readonly LinkedInExpiryMonitor _linkedIn = linkedIn;
	private readonly ActivityDigest _digest = digest;
	private readonly EmailOptions _email = email.Value;
	private readonly TimeProvider _clock = clock;
	private readonly ILogger<MonitoringHostedService> _logger = logger;

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		if (!_scheduler.Enabled || !_email.Enabled)
		{
			return;
		}

		await Task.WhenAll(
			WatchAsync("Scheduler", _scheduler.CheckAsync, stoppingToken),
			WatchAsync("LinkedIn", _linkedIn.CheckAsync, stoppingToken),
			WatchAsync("Digest", _digest.CheckAsync, stoppingToken));
	}

	private async Task WatchAsync(string name, Func<CancellationToken, Task> checkAsync, CancellationToken ct)
	{
		using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5), _clock);
		do
		{
			try
			{
				await checkAsync(ct);
			}
			catch (Exception ex) when (!ct.IsCancellationRequested)
			{
				_logger.LogError(ex, "{Monitor} check failed. Will retry on the next pass.", name);
			}
		}
		while (await timer.WaitForNextTickAsync(ct));
	}
}
