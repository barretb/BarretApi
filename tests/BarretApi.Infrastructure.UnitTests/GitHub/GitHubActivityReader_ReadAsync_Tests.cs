using System.Net;
using System.Net.Http.Json;
using BarretApi.Core.Interfaces;
using BarretApi.Infrastructure.GitHub;
using NSubstitute;
using Shouldly;

namespace BarretApi.Infrastructure.UnitTests.GitHub;

public sealed class GitHubActivityReader_ReadAsync_Tests
{
	private sealed class Handler : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var uri = request.RequestUri!;
			if (uri.AbsolutePath.EndsWith("/commits", StringComparison.Ordinal))
			{
				uri.Query.ShouldContain("since=2026-01-05T00:00:00Z&until=2026-01-11T23:59:59Z");
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict));
			}
			var page = uri.Query.EndsWith("page=1", StringComparison.Ordinal) ? Enumerable.Range(1, 100) : [100, 101, 102];
			var pulls = page.Select(number => new
			{
				number,
				merged_at = number < 100 ? "2026-01-12T00:00:00Z" : number == 102 ? null : "2026-01-05T00:00:00Z",
				updated_at = "2026-01-12T00:00:00Z"
			});
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(pulls) });
		}
	}

	[Fact]
	public async Task CountsUniqueMergesWithinWeek_GivenOverlappingPages()
	{
		using var client = new HttpClient(new Handler()) { BaseAddress = new Uri("https://api.github.com") };
		var releases = Substitute.For<IGitHubReleaseReader>();
		releases.GetPublishedAsync("org/demo", Arg.Any<CancellationToken>()).Returns([]);
		var start = new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero);

		var activity = await new GitHubActivityReader(client, releases).ReadAsync("org/demo", start, start.AddDays(7), default);

		activity.Commits.ShouldBe(0);
		activity.MergedPulls.ShouldBe(2);
		activity.MorePulls.ShouldBeFalse();
	}
}
