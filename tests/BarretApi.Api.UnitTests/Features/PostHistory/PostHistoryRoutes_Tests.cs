using System.Net;
using System.Net.Http.Json;
using BarretApi.Api.Auth;
using BarretApi.Api.Features.PostHistory;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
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
	private readonly WebApplication _app;
	private readonly HttpClient _client;

	public PostHistoryRoutes_Tests()
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		builder.Services.AddSingleton(_repository);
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
