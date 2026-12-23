using System.Net;
using System.Net.Http.Json;
using BarretApi.Api.Auth;
using BarretApi.Api.Features.Jobs;
using BarretApi.Api.Scheduling;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using FastEndpoints;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;

namespace BarretApi.Api.UnitTests.Features.Jobs;

[Collection<FastEndpointsCollection>]
public sealed class SchedulerHealthEndpoint_HandleAsync_Tests
{
	[Fact]
	public async Task ProtectsDetailsAndRestoresPublicHealth_GivenMissedTicks()
	{
		var ct = TestContext.Current.CancellationToken;
		var jobs = Substitute.For<IScheduledJobRepository>();
		jobs.GetAllAsync(Arg.Any<CancellationToken>()).Returns([new ScheduledJobRecord
		{
			Name = "daily-tip", DisplayName = "Daily tip", JobType = "tip-of-day", CronExpression = "0 12 * * *",
			IsEnabled = true, ArgumentsJson = "private arguments", LastRunError = "private error"
		}]);
		var clock = Substitute.For<TimeProvider>();
		var now = DateTimeOffset.UtcNow;
		clock.GetUtcNow().Returns(_ => now);
		var monitor = new SchedulerMonitor(jobs, Options.Create(new JobSchedulerOptions { Enabled = true }),
			clock, Substitute.For<IEmailNotificationService>());
		await using var app = CreateHost(monitor);
		await app.StartAsync(ct);
		using var client = app.GetTestClient();
		now = now.AddMinutes(11);

		const string Path = "/api/monitoring/scheduler";
		using var denied = await client.GetAsync(Path, ct);
		denied.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		using var publicStatus = await client.GetAsync("/health", ct);
		publicStatus.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
		(await publicStatus.Content.ReadAsStringAsync(ct)).ShouldNotContain("daily-tip");

		client.DefaultRequestHeaders.Add(ApiKeyAuthHandler.HeaderName, "test-key");
		using var details = await client.GetAsync(Path, ct);
		details.StatusCode.ShouldBe(HttpStatusCode.OK);
		(await details.Content.ReadAsStringAsync(ct)).ShouldNotContain("private");
		var body = await details.Content.ReadFromJsonAsync<SchedulerHealthResponse>(ct);
		body!.Issues.Select(i => i.Reason).ShouldBe(["Heartbeat", "Overdue"]);

		monitor.RecordSuccess();
		using var healthy = await client.GetAsync("/health", ct);
		healthy.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	private static WebApplication CreateHost(SchedulerMonitor monitor)
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		builder.Services.AddSingleton(monitor);
		builder.Services.AddHealthChecks().AddCheck<SchedulerHealthCheck>("scheduler");
		builder.Configuration["Auth:ApiKey"] = "test-key";
		builder.Services.Configure<ApiKeyOptions>(builder.Configuration.GetSection(ApiKeyOptions.SectionName));
		builder.Services.AddAuthentication(ApiKeyAuthHandler.SchemeName)
			.AddScheme<AuthenticationSchemeOptions, ApiKeyAuthHandler>(ApiKeyAuthHandler.SchemeName, null);
		builder.Services.AddAuthorization();
		builder.Services.AddFastEndpoints(options =>
		{
			options.Assemblies = [typeof(SchedulerHealthEndpoint).Assembly];
			options.Filter = type => type == typeof(SchedulerHealthEndpoint);
		});
		var app = builder.Build();
		app.UseAuthentication();
		app.UseAuthorization();
		app.UseFastEndpoints();
		app.MapDefaultEndpoints();
		return app;
	}
}
