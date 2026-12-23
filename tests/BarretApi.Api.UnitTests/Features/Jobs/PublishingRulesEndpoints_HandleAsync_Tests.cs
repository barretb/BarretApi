using System.Net;
using System.Net.Http.Json;
using BarretApi.Api.Auth;
using BarretApi.Api.Features.Jobs;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using FastEndpoints;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;

namespace BarretApi.Api.UnitTests.Features.Jobs;

[Collection<FastEndpointsCollection>]
public sealed class PublishingRulesEndpoints_HandleAsync_Tests
{
	private const string RulesPath = "/api/automation/publishing-rules";
	private const string PausePath = "/api/automation/pause";

	[Fact]
	public async Task ValidatesRulesAndKeepsPauseIndependent_GivenAuthenticatedRequests()
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		var store = Substitute.For<IPublishingRuleStore>();
		var state = new PublishingState(new());
		store.ReadAsync(Arg.Any<CancellationToken>()).Returns(_ => state);
		store.TrySaveAsync(Arg.Do<PublishingState>(s => state = s), null, null, Arg.Any<CancellationToken>()).Returns(true);
		builder.Services.AddSingleton(store);
		builder.Services.AddSingleton(TimeProvider.System);
		builder.Services.AddSingleton<PublishingGate>();
		builder.Configuration["Auth:ApiKey"] = "publishing-test-key";
		builder.Services.Configure<ApiKeyOptions>(builder.Configuration.GetSection(ApiKeyOptions.SectionName));
		builder.Services.AddAuthentication(ApiKeyAuthHandler.SchemeName)
			.AddScheme<AuthenticationSchemeOptions, ApiKeyAuthHandler>(ApiKeyAuthHandler.SchemeName, null);
		builder.Services.AddAuthorization();
		builder.Services.AddFastEndpoints(o =>
		{
			o.Assemblies = [typeof(GetPublishingRulesEndpoint).Assembly];
			o.Filter = t => t.Namespace == typeof(GetPublishingRulesEndpoint).Namespace && t.Name.Contains("Publishing");
		});
		await using var app = builder.Build();
		app.UseAuthentication();
		app.UseAuthorization();
		app.UseFastEndpoints();
		await app.StartAsync();
		using var client = app.GetTestClient();

		(await client.GetAsync(RulesPath)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		(await client.PutAsJsonAsync(PausePath, new { durationMinutes = 60 })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		(await client.DeleteAsync(PausePath)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		(await client.PutAsJsonAsync(RulesPath, new PublishingRules())).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		client.DefaultRequestHeaders.Add(ApiKeyAuthHandler.HeaderName, "publishing-test-key");
		(await client.PutAsJsonAsync(PausePath, new { durationMinutes = 0 })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await client.PutAsJsonAsync(RulesPath, new { })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		foreach (var invalid in new PublishingRules[]
		{
			new(-1), new(0, 366), new(QuietStart: new(10, 0)), new(QuietStart: new(1, 0), QuietEnd: new(1, 0)),
			new(TimeZoneId: "no-such-zone")
		})
		{
			(await client.PutAsJsonAsync(RulesPath, invalid)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		}
		(await client.PutAsJsonAsync(PausePath, new { durationMinutes = 60 })).EnsureSuccessStatusCode();
		var rules = new PublishingRules(15, 7, new(22, 0), new(7, 0), "America/New_York");
		(await client.PutAsJsonAsync(RulesPath, rules)).EnsureSuccessStatusCode();
		var current = await client.GetFromJsonAsync<PublishingRulesResponse>(RulesPath);
		current!.Rules.ShouldBe(rules);
		current.HoldReason.ShouldBe("Paused");
		current.PausedUntilUtc.ShouldNotBeNull();

		(await client.DeleteAsync(PausePath)).EnsureSuccessStatusCode();
		var resumed = await client.GetFromJsonAsync<PublishingRulesResponse>(RulesPath);
		resumed!.PausedUntilUtc.ShouldBeNull();
		resumed.Rules.ShouldBe(rules);
	}
}
