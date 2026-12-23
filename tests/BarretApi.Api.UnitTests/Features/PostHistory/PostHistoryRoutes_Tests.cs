using System.Net;
using System.Net.Http.Json;
using BarretApi.Api.Auth;
using BarretApi.Api.Features.PostHistory;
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

namespace BarretApi.Api.UnitTests.Features.PostHistory;

[Collection<FastEndpointsCollection>]
public sealed class PostHistoryRoutes_Tests : IAsyncDisposable
{
	private const string Path = "/api/social-posts/history";
	private const string Id = "2516035550000000000-123456789012345678901234567890ab";
	private readonly IPostHistoryRepository _repository = Substitute.For<IPostHistoryRepository>();
	private readonly IHistoryRetryService _retry = Substitute.For<IHistoryRetryService>();
	private readonly WebApplication _app;
	private readonly HttpClient _client;

	public PostHistoryRoutes_Tests()
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		builder.Services.AddSingleton(_repository);
		builder.Services.AddSingleton(_retry);
		builder.Services.AddSingleton(TimeProvider.System);
		builder.Services.AddSingleton<PublishingAnalytics>();
		builder.Configuration["Auth:ApiKey"] = "test-key";
		builder.Services.Configure<ApiKeyOptions>(builder.Configuration.GetSection(ApiKeyOptions.SectionName));
		builder.Services.AddAuthentication(ApiKeyAuthHandler.SchemeName)
			.AddScheme<AuthenticationSchemeOptions, ApiKeyAuthHandler>(ApiKeyAuthHandler.SchemeName, null);
		builder.Services.AddAuthorization();
		builder.Services.AddFastEndpoints(options =>
		{
			options.Assemblies = [typeof(ListPostHistoryEndpoint).Assembly];
			options.Filter = type => type.Namespace == typeof(ListPostHistoryEndpoint).Namespace;
		});
		_app = builder.Build();
		_app.UseAuthentication();
		_app.UseAuthorization();
		_app.UseFastEndpoints();
		_app.StartAsync().GetAwaiter().GetResult();
		_client = _app.GetTestClient();
		_client.DefaultRequestHeaders.Add(ApiKeyAuthHandler.HeaderName, "test-key");
	}

	[Fact]
	public async Task CountsUniquePostsAndSeparateAttempts_GivenMultiPageAnalytics()
	{
		var original = new PostHistoryDetails
		{
			Id = "first", Source = "rss-promotion", Text = "entry", Status = "Failed", Kind = "Automated",
			AttemptedAtUtc = DateTimeOffset.UtcNow, CompletedAtUtc = DateTimeOffset.UtcNow, Hashtags = [], PublicationId = "article",
			Results = [new() { Platform = "bluesky", Success = false }, new() { Platform = "mastodon", Success = true }]
		};
		var retry = original with { Id = "retry", RetryOfId = "first", Results = [new() { Platform = "bluesky", Success = true }] };
		_repository.ListAsync(Arg.Any<PostHistoryQuery>(), Arg.Any<CancellationToken>()).Returns(
			new PostHistoryPage([original], "more"), new PostHistoryPage([retry], null));

		var report = (await _client.GetFromJsonAsync<PublishingReport>("/api/monitoring/publishing?days=7"))!;

		report.Overall.Publications.ShouldBe(1);
		report.Overall.Attempts.ShouldBe(3);
		report.Overall.SuccessPercent.ShouldBe(66.67m);
		report.Platforms.Single(p => p.Name == "bluesky").Retries.ShouldBe(1);
		report.Days.Count.ShouldBe(1);
		(await _client.GetAsync("/api/monitoring/publishing?days=0")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	public async Task RequiresAuthentication_GivenRetryRequest()
	{
		_client.DefaultRequestHeaders.Remove(ApiKeyAuthHandler.HeaderName);

		using var response = await _client.PostAsJsonAsync($"{Path}/{Id}/retry", new { platforms = new[] { "bluesky" } });

		response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		await _retry.DidNotReceiveWithAnyArgs().RetryAsync(default!, default);
	}

	[Theory]
	[InlineData("""{}""")]
	[InlineData("""{"platforms":null}""")]
	[InlineData("""{"platforms":[]}""")]
	[InlineData("""{"platforms":["test"]}""")]
	[InlineData("""{"platforms":["bluesky","Bluesky"]}""")]
	[InlineData("""{"platforms":["bluesky"],"text":"replacement"}""")]
	public async Task RejectsInvalidRetry_GivenInvalidBody(string body)
	{
		using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

		using var response = await _client.PostAsync($"{Path}/{Id}/retry", content);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		await _retry.DidNotReceiveWithAnyArgs().RetryAsync(default!, default);
	}

	[Theory]
	[InlineData("Succeeded", 200)]
	[InlineData("Partial", 207)]
	[InlineData("Failed", 502)]
	public async Task ReturnsOnlyPublicReceipts_GivenACompletedRetry(string status, int expected)
	{
		var post = new PostHistoryDetails
		{
			Id = "new",
			RetryOfId = Id,
			Kind = "Immediate",
			Source = "post",
			Status = status,
			AttemptedAtUtc = DateTimeOffset.UtcNow,
			CompletedAtUtc = DateTimeOffset.UtcNow,
			Text = "original",
			Hashtags = [],
			Results = [],
			RetryBlob = "private-blob",
			Version = "private-version"
		};
		_retry.RetryAsync(Arg.Is<RetryHistoryCommand>(c => c != null && c.Id == Id && c.ConfirmNotPublished
			&& c.Platforms.Single() == "mastodon"), Arg.Any<CancellationToken>()).Returns(new HistoryRetryResult(post));

		using var response = await _client.PostAsJsonAsync($"{Path}/{Id}/retry",
			new { platforms = new[] { "mastodon" }, confirmNotPublished = true });

		((int)response.StatusCode).ShouldBe(expected);
		var body = await response.Content.ReadAsStringAsync();
		body.ShouldContain(Id);
		body.ShouldNotContain("private-");
	}

	[Theory]
	[InlineData(null, 404)]
	[InlineData("Already published", 409)]
	public async Task ReturnsError_GivenUnavailableAttempt(string? conflict, int expected)
	{
		_retry.RetryAsync(Arg.Any<RetryHistoryCommand>(), Arg.Any<CancellationToken>()).Returns(new HistoryRetryResult(null, conflict));

		using var response = await _client.PostAsJsonAsync($"{Path}/{Id}/retry", new { platforms = new[] { "mastodon" } });

		((int)response.StatusCode).ShouldBe(expected);
	}

	[Theory]
	[InlineData("")]
	[InlineData("/" + Id)]
	public async Task RejectsAnonymousRequests_GivenHistoryRoute(string path)
	{
		_client.DefaultRequestHeaders.Remove(ApiKeyAuthHandler.HeaderName);

		using var response = await _client.GetAsync(Path + path);

		response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
	}

	[Theory]
	[InlineData("?status=bad")]
	[InlineData("?kind=other")]
	[InlineData("?pageSize=101")]
	[InlineData("?pageSize=0")]
	[InlineData("?continuationToken=bad")]
	[InlineData("?from=2026-09-30&to=2026-09-01")]
	[InlineData("?platform=unrecognized")]
	[InlineData("/invalid-id")]
	public async Task ReturnsBadRequest_GivenInvalidFiltersOrId(string path)
	{
		using var response = await _client.GetAsync(Path + path);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		await _repository.DidNotReceiveWithAnyArgs().ListAsync(default!, default);
		await _repository.DidNotReceiveWithAnyArgs().GetAsync(default!, default);
	}

	[Fact]
	public async Task ReturnsReceiptsAndToken_GivenFilteredQuery()
	{
		var post = new PostHistoryDetails
		{
			Id = Id,
			AttemptedAtUtc = DateTimeOffset.UtcNow,
			CompletedAtUtc = DateTimeOffset.UtcNow,
			Text = "tip",
			Kind = "Automated",
			Job = new PostingJobDetails("daily", "run-1", "Scheduled", 2) { PublicationId = "publication-1" },
			Source = "tip-of-day",
			Status = "Succeeded",
			Hashtags = [],
			Results = [new PostDeliveryDetails { Platform = "bluesky", Success = true, PostId = "posted" }]
		};
		_repository.ListAsync(Arg.Any<PostHistoryQuery>(), Arg.Any<CancellationToken>()).Returns(new PostHistoryPage([post], "next"));
		_repository.GetAsync(Id, Arg.Any<CancellationToken>()).Returns(post);

		var page = await _client.GetFromJsonAsync<ListPostHistoryResponse>(
			Path + "?status=Succeeded&kind=Automated&source=tip-of-day&jobName=daily&platform=bluesky&pageSize=5&continuationToken=" + Id);
		var details = await _client.GetFromJsonAsync<GetPostHistoryResponse>(Path + "/" + Id);

		page!.Posts.Single().Id.ShouldBe(Id);
		page.Posts.Single().Job!.PublicationId.ShouldBe("publication-1");
		page.ContinuationToken.ShouldBe("next");
		details!.Post.Results.Single().PostId.ShouldBe("posted");
		details.Post.Job.ShouldBe(post.Job);
		await _repository.Received(1).ListAsync(Arg.Is<PostHistoryQuery>(q => q != null && q.Kind == "Automated"
			&& q.Platform == "bluesky" && q.Status == "Succeeded" && q.JobName == "daily"
			&& q.Source == "tip-of-day" && q.PageSize == 5 && q.ContinuationToken == Id), Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task ReturnsNotFound_GivenMissingRecord()
	{
		using var response = await _client.GetAsync(Path + "/" + Id);

		response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	public async ValueTask DisposeAsync()
	{
		_client.Dispose();
		await _app.DisposeAsync();
	}
}
