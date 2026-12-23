using System.Net;
using System.Net.Http.Json;
using BarretApi.Core.Models;
using BarretApi.Infrastructure.GitHub;
using Shouldly;

namespace BarretApi.Infrastructure.UnitTests.GitHub;

public sealed class GitHubReleaseReader_GetPublishedAsync_Tests
{
	private sealed class Handler(HttpResponseMessage response) : HttpMessageHandler
	{
		private readonly HttpResponseMessage _response = response;

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			request.Method.ShouldBe(HttpMethod.Get);
			request.RequestUri!.AbsoluteUri.ShouldBe("https://api.github.com/repos/example/demo/releases?per_page=100");
			request.Headers.Authorization.ShouldBeNull();
			return Task.FromResult(_response);
		}
	}

	private static HttpClient Client(HttpResponseMessage response)
	{
		return new HttpClient(new Handler(response)) { BaseAddress = new Uri("https://api.github.com") };
	}

	[Fact]
	public async Task ReadsOnlyPublishedReleases_GivenMixedPublicResponse()
	{
		using var client = Client(new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = JsonContent.Create(new object[]
			{
				new { id = 1, draft = true, published_at = "2026-01-01T00:00:00Z" },
				new { id = 2, draft = false },
				new { id = 3, tag_name = "v3", name = "Example", body = "Changes", draft = false, prerelease = true,
					html_url = "https://github.com/Example/Demo/releases/tag/v3", published_at = "2026-01-03T00:00:00Z" }
			})
		});

		var result = await new GitHubReleaseReader(client).GetPublishedAsync("example/demo", default);

		var release = result.ShouldHaveSingleItem();
		release.Id.ShouldBe(3);
		release.Tag.ShouldBe("v3");
		release.Prerelease.ShouldBeTrue();
		release.Notes.ShouldBe("Changes");
		release.PublishedAtUtc.Day.ShouldBe(3);
	}

	[Theory]
	[InlineData("https://github.com/example/other/releases/tag/v1", typeof(GitHubRepositoryMismatchException))]
	[InlineData("https://other.test/example/demo/releases/tag/v1", typeof(InvalidDataException))]
	public async Task RejectsUnexpectedTarget_GivenUnrelatedLink(string url, Type expected)
	{
		using var client = Client(new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = JsonContent.Create(new[] { new { id = 1, tag_name = "v1", html_url = url, published_at = DateTimeOffset.UtcNow } })
		});

		var exception = await Record.ExceptionAsync(() => new GitHubReleaseReader(client).GetPublishedAsync("example/demo", default));
		exception.ShouldNotBeNull().GetType().ShouldBe(expected);
	}

	[Theory]
	[InlineData(404)]
	[InlineData(429)]
	[InlineData(503)]
	public async Task PreservesProviderFailure_GivenUnsuccessfulRequest(int code)
	{
		using var client = Client(new HttpResponseMessage((HttpStatusCode)code));

		var error = await Should.ThrowAsync<HttpRequestException>(() => new GitHubReleaseReader(client).GetPublishedAsync("example/demo", default));

		error.StatusCode.ShouldBe((HttpStatusCode)code);
	}
}
