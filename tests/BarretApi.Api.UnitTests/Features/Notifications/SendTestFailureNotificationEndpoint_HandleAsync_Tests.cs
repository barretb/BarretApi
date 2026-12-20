using System.Net;
using System.Net.Http.Json;
using BarretApi.Api.Auth;
using BarretApi.Api.Features.Notifications;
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

namespace BarretApi.Api.UnitTests.Features.Notifications;

[Collection<FastEndpointsCollection>]
public sealed class SendTestFailureNotificationEndpoint_HandleAsync_Tests : IAsyncDisposable
{
	private const string Route = "/api/notifications/test-failure";
	private readonly IEmailNotificationService _email = Substitute.For<IEmailNotificationService>();
	private readonly WebApplication _app;
	private readonly HttpClient _client;

	public SendTestFailureNotificationEndpoint_HandleAsync_Tests()
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		builder.Services.AddSingleton(_email);
		builder.Services.AddSingleton<TestFailureNotificationService>();
		builder.Configuration["Auth:ApiKey"] = "test-key";
		builder.Services.Configure<ApiKeyOptions>(builder.Configuration.GetSection(ApiKeyOptions.SectionName));
		builder.Services.AddAuthentication(ApiKeyAuthHandler.SchemeName)
			.AddScheme<AuthenticationSchemeOptions, ApiKeyAuthHandler>(ApiKeyAuthHandler.SchemeName, null);
		builder.Services.AddAuthorization();
		builder.Services.AddFastEndpoints(options =>
		{
			options.Assemblies = [typeof(SendTestFailureNotificationEndpoint).Assembly];
			options.Filter = type => type.Namespace == typeof(SendTestFailureNotificationEndpoint).Namespace;
		});
		_app = builder.Build();
		_app.UseAuthentication();
		_app.UseAuthorization();
		_app.UseFastEndpoints();
		_app.StartAsync().GetAwaiter().GetResult();
		_client = _app.GetTestClient();
		_client.DefaultRequestHeaders.Add(ApiKeyAuthHandler.HeaderName, "test-key");
	}

	[Theory]
	[InlineData(null)]
	[InlineData("wrong-key")]
	public async Task DoesNotSend_GivenMissingOrInvalidKey(string? key)
	{
		_client.DefaultRequestHeaders.Remove(ApiKeyAuthHandler.HeaderName);
		if (key is not null)
		{
			_client.DefaultRequestHeaders.Add(ApiKeyAuthHandler.HeaderName, key);
		}

		using var response = await _client.PostAsync(Route, null);

		response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		_email.ReceivedCalls().ShouldBeEmpty();
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task RejectsOverrides_GivenBodyOrQuery(bool body)
	{
		using var response = body
			? await _client.PostAsJsonAsync(Route, new { toAddress = "other@example.invalid", subject = "changed" })
			: await _client.PostAsync(Route + "?toAddress=other@example.invalid", null);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		_email.ReceivedCalls().ShouldBeEmpty();
	}

	[Theory]
	[InlineData(EmailDeliveryStatus.Accepted, 200)]
	[InlineData(EmailDeliveryStatus.Failed, 502)]
	[InlineData(EmailDeliveryStatus.Disabled, 503)]
	public async Task ReportsActualOutcome_GivenEmptyAuthenticatedPost(EmailDeliveryStatus outcome, int code)
	{
		_email.SendPostFailureNotificationAsync(Arg.Any<string>(), Arg.Any<FailureEmailDetails>(),
			Arg.Any<IDictionary<string, string>>(), Arg.Any<CancellationToken>()).Returns(outcome);

		using var response = await _client.PostAsync(Route, null);

		((int)response.StatusCode).ShouldBe(code);
		var result = await response.Content.ReadFromJsonAsync<TestFailureNotificationResponse>();
		result.ShouldNotBeNull().Accepted.ShouldBe(outcome == EmailDeliveryStatus.Accepted);
		result.Message.ShouldNotBeNullOrWhiteSpace();
		_email.ReceivedCalls().Count().ShouldBe(1);
	}

	public async ValueTask DisposeAsync()
	{
		_client.Dispose();
		await _app.DisposeAsync();
	}
}
