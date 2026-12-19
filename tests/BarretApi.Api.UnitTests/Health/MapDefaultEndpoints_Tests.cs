using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Shouldly;

namespace BarretApi.Api.UnitTests.Health;

public sealed class MapDefaultEndpoints_Tests
{
	[Theory]
	[InlineData(HealthStatus.Healthy, HttpStatusCode.OK)]
	[InlineData(HealthStatus.Unhealthy, HttpStatusCode.ServiceUnavailable)]
	public async Task ReportsOnlyStatusAndRevision_InProduction(HealthStatus status, HttpStatusCode expectedCode)
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
		builder.WebHost.UseTestServer();
		builder.Services.AddHealthChecks().AddCheck("private-name", () => new HealthCheckResult(status, "private details"));
		await using var app = builder.Build();
		app.MapDefaultEndpoints();
		var ct = TestContext.Current.CancellationToken;
		await app.StartAsync(ct);
		using var client = app.GetTestClient();

		using var response = await client.GetAsync("/health", ct);

		response.StatusCode.ShouldBe(expectedCode);
		var version = typeof(MapDefaultEndpoints_Tests).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
		var revision = version?.InformationalVersion.Split('+', 2).ElementAtOrDefault(1);
		(await response.Content.ReadAsStringAsync(ct)).ShouldBe($"{status} {revision}".TrimEnd());
		response.Headers.CacheControl?.NoStore.ShouldBeTrue();
	}
}
