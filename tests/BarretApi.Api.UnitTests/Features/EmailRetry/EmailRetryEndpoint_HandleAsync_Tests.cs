using System.Net;
using System.Net.Http.Json;
using BarretApi.Api.Features.EmailRetry;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using FastEndpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;

namespace BarretApi.Api.UnitTests.Features.EmailRetry;

[Collection<FastEndpointsCollection>]
public sealed class EmailRetryEndpoint_HandleAsync_Tests : IAsyncDisposable
{
	private const string Route = "/api/notifications/retry";
	private const string Id = "2516035550000000000-123456789012345678901234567890ab";
	private readonly IHistoryRetryService _retry = Substitute.For<IHistoryRetryService>();
	private readonly IDataProtectionProvider _provider = new EphemeralDataProtectionProvider();
	private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
	private readonly WebApplication _app;
	private readonly HttpClient _client;
	private readonly EmailRetryLinks _links;

	public EmailRetryEndpoint_HandleAsync_Tests()
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		_links = CreateLinks("https://alerts.example.org");
		builder.Services.AddSingleton(_links);
		builder.Services.AddSingleton(_retry);
		builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
		builder.Services.AddFastEndpoints(o =>
		{
			o.Assemblies = [typeof(EmailRetryEndpoint).Assembly];
			o.Filter = t => t.Namespace == typeof(EmailRetryEndpoint).Namespace;
		});
		_app = builder.Build();
		_app.UseCors();
		_app.UseFastEndpoints();
		_app.StartAsync().GetAwaiter().GetResult();
		_client = _app.GetTestClient();
	}

	[Fact]
	public async Task DoesNotRetry_GivenLinkScannerOrReview()
	{
		var token = Token(FailureAction.Verify);
		_retry.PreviewAsync(Id, "mastodon", Arg.Any<CancellationToken>()).Returns(
			[new RetryPreviewSegment("Original #test", [new RetryPreviewImage([1, 2, 3], "caption")])]);

		using var page = await _client.GetAsync(Route);
		using var preview = await _client.PostAsJsonAsync(Route, new { token, action = "review" });

		page.StatusCode.ShouldBe(HttpStatusCode.OK);
		page.Headers.CacheControl!.NoStore.ShouldBeTrue();
		page.Headers.GetValues("Content-Security-Policy").Single().ShouldContain("frame-ancestors 'none'");
		page.Headers.GetValues("Content-Security-Policy").Single().ShouldContain("img-src data:");
		(await page.Content.ReadAsStringAsync()).ShouldContain("history.replaceState");
		preview.StatusCode.ShouldBe(HttpStatusCode.OK);
		preview.Headers.CacheControl!.NoStore.ShouldBeTrue();
		var details = await preview.Content.ReadFromJsonAsync<EmailRetryResponse>();
		details.ShouldNotBeNull().HistoryId.ShouldBe(Id);
		details.Platform.ShouldBe("mastodon");
		details.RequiresVerification.ShouldBeTrue();
		var segment = details.Preview.ShouldNotBeNull().Single();
		segment.Text.ShouldBe("Original #test");
		segment.Images.Single().Jpeg.ShouldBe(new byte[] { 1, 2, 3 });
		segment.Images.Single().AltText.ShouldBe("caption");
		await _retry.Received(1).PreviewAsync(Id, "mastodon", Arg.Any<CancellationToken>());
		await _retry.DidNotReceiveWithAnyArgs().RetryAsync(default!, default);
	}

	[Fact]
	public async Task DoesNotOfferConfirmation_GivenUnavailableHistory()
	{
		using var response = await _client.PostAsJsonAsync(Route, new { token = Token(), action = "review" });

		response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		var result = await response.Content.ReadFromJsonAsync<EmailRetryResponse>();
		result.ShouldNotBeNull().Preview.ShouldBeNull();
		await _retry.DidNotReceiveWithAnyArgs().RetryAsync(default!, default);
	}

	[Fact]
	public async Task RejectsInvalidReview_GivenBadTicketOrPlatformOverride()
	{
		using var invalid = await _client.PostAsJsonAsync(Route, new { token = "bogus", action = "review" });
		using var changed = await _client.PostAsJsonAsync(Route, new { token = Token(), action = "review", platform = "linkedin" });

		invalid.StatusCode.ShouldBe(HttpStatusCode.Gone);
		changed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		_retry.ReceivedCalls().ShouldBeEmpty();
	}

	[Fact]
	public async Task ReturnsOnlySampleContent_GivenTestEmailReview()
	{
		using var response = await _client.PostAsJsonAsync(Route, new { token = Token(simulation: true), action = "review" });

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var result = await response.Content.ReadFromJsonAsync<EmailRetryResponse>();
		result.ShouldNotBeNull().Simulation.ShouldBeTrue();
		var segment = result.Preview.ShouldNotBeNull().Single();
		segment.Text.ShouldContain("#PowerAutomate");
		segment.Images.Single().Jpeg.Length.ShouldBeGreaterThan(0);
		segment.Images.Single().AltText.ShouldNotBeNullOrWhiteSpace();
		_retry.ReceivedCalls().ShouldBeEmpty();
	}

	[Fact]
	public async Task RejectsInvalidOrExpiredCredential_GivenRetry()
	{
		var token = Token();
		var old = new FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(-2));
		var past = CreateLinks("https://alerts.example.org", old);
		var expired = new Uri(past.Create(Id, Failure(), false)!).Fragment[1..];
		foreach (var invalid in new[] { "", "bogus", token[..40] + "x" + token[41..] + "x", expired })
		{
			using var response = await _client.PostAsJsonAsync(Route, new { token = invalid, action = "retry" });
			response.StatusCode.ShouldBe(HttpStatusCode.Gone);
		}
		_retry.ReceivedCalls().ShouldBeEmpty();
	}

	[Fact]
	public async Task RequiresExplicitVerification_GivenAmbiguousDelivery()
	{
		using var response = await _client.PostAsJsonAsync(Route, new { token = Token(FailureAction.Verify), action = "retry" });

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		_retry.ReceivedCalls().ShouldBeEmpty();
	}

	[Fact]
	public async Task RejectsOverrides_GivenExtraFieldsOrQueryOrCrossSiteRequest()
	{
		var token = Token();
		using var body = await _client.PostAsJsonAsync(Route, new { token, action = "retry", platform = "linkedin", id = "other" });
		using var query = await _client.PostAsJsonAsync(Route + "?action=retry", new { token, action = "review" });
		using var missing = await _client.PostAsJsonAsync(Route, new { token });
		_client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
		_client.DefaultRequestHeaders.Add("Origin", "https://other.example.org");
		using var cross = await _client.PostAsJsonAsync(Route, new { token, action = "retry" });

		foreach (var response in new[] { body, query, missing, cross })
		{
			response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		}
		cross.Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse();
		_retry.ReceivedCalls().ShouldBeEmpty();
	}

	[Theory]
	[InlineData(FailureAction.Retry, false)]
	[InlineData(FailureAction.Verify, true)]
	public async Task RetriesOnlyTheAuthorizedDelivery_GivenConfirmation(FailureAction action, bool verification)
	{
		_retry.RetryAsync(Arg.Any<RetryHistoryCommand>(), Arg.Any<CancellationToken>())
			.Returns(new HistoryRetryResult(Receipt("Succeeded")), new HistoryRetryResult(null, "Already claimed"));
		var request = new { token = Token(action), action = "retry", confirmNotPublished = true };

		using var response = await _client.PostAsJsonAsync(Route, request);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var result = await response.Content.ReadFromJsonAsync<EmailRetryResponse>();
		result.ShouldNotBeNull().HistoryId.ShouldBe("new-id");
		await _retry.Received(1).RetryAsync(Arg.Is<RetryHistoryCommand>(c =>
			c.Id == Id && c.Platforms.Single() == "mastodon" && c.ConfirmNotPublished == verification), Arg.Any<CancellationToken>());
		using var replay = await _client.PostAsJsonAsync(Route, request);
		replay.StatusCode.ShouldBe(HttpStatusCode.Conflict);
	}

	[Fact]
	public async Task ReturnsNewIdWithoutPrivateContent_GivenAnotherFailure()
	{
		_retry.RetryAsync(Arg.Any<RetryHistoryCommand>(), Arg.Any<CancellationToken>())
			.Returns(new HistoryRetryResult(Receipt("Failed")));

		using var response = await _client.PostAsJsonAsync(Route, new { token = Token(), action = "retry" });

		response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
		var body = await response.Content.ReadAsStringAsync();
		body.ShouldContain("new-id");
		body.ShouldNotContain("private");
	}

	[Fact]
	public async Task CannotPublish_GivenTestEmail()
	{
		var token = Token(FailureAction.Verify, true);
		using var response = await _client.PostAsJsonAsync(Route, new { token, action = "retry", confirmNotPublished = true });

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var result = await response.Content.ReadFromJsonAsync<EmailRetryResponse>();
		result.ShouldNotBeNull().Simulation.ShouldBeTrue();
		_retry.ReceivedCalls().ShouldBeEmpty();
	}

	[Theory]
	[InlineData("http://unsafe.example.org")]
	[InlineData("https://username@example.org")]
	[InlineData("https://example.org/?id=abc")]
	[InlineData("https://example.org/#anything")]
	public void SkipsUnsafeOrigin_GivenInvalidConfiguration(string url)
	{
		CreateLinks(url).Create(Id, Failure(), false).ShouldBeNull();
		CreateLinks(url).CreateLinkedInReconnect().ShouldBeNull();
	}

	[Fact]
	public void CreatesPublicReconnectLink_GivenPersonalAccount()
	{
		_links.CreateLinkedInReconnect().ShouldBe("https://alerts.example.org/api/linkedin/reconnect");
		CreateLinks("https://alerts.example.org", author: "urn:li:organization:123").CreateLinkedInReconnect().ShouldBeNull();
	}

	private string Token(FailureAction action = FailureAction.Retry, bool simulation = false)
	{
		var url = _links.Create(Id, Failure(action), simulation);
		url.ShouldNotBeNull().ShouldStartWith($"https://alerts.example.org{Route}#");
		url.ShouldNotContain(Id);
		return new Uri(url).Fragment[1..];
	}

	private static PlatformFailure Failure(FailureAction action = FailureAction.Retry)
	{
		return new PlatformFailure("mastodon", "RATE_LIMITED", action);
	}

	private EmailRetryLinks CreateLinks(string url, TimeProvider? clock = null, string author = "urn:li:person:abc")
	{
		var options = Options.Create(new EmailOptions
		{
			RetryBaseUrl = url,
			Username = "",
			Password = "",
			SmtpHost = "",
			FromName = "",
			FromAddress = "",
			ToAddress = ""
		});
		return new EmailRetryLinks(_provider, options, clock ?? _clock, NullLogger<EmailRetryLinks>.Instance,
			Options.Create(new LinkedInOptions { AuthorUrn = author }));
	}

	private static PostHistoryDetails Receipt(string status)
	{
		return new PostHistoryDetails
		{
			Id = "new-id",
			Status = status,
			Kind = "Automated",
			Source = "rss",
			Text = "private text",
			RetryBlob = "private path",
			AttemptedAtUtc = DateTimeOffset.UtcNow,
			CompletedAtUtc = DateTimeOffset.UtcNow,
			Hashtags = [],
			Results = []
		};
	}

	public async ValueTask DisposeAsync()
	{
		_client.Dispose();
		await _app.DisposeAsync();
	}
}
