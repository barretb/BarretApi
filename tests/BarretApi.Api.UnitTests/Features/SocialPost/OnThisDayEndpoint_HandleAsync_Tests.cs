using System.Net;
using System.Net.Http.Json;
using BarretApi.Api.Features.SocialPost;
using BarretApi.Core.Models;
using NSubstitute;
using Shouldly;

namespace BarretApi.Api.UnitTests.Features.SocialPost;

public sealed partial class SocialCardEndpoint_HandleAsync_Tests
{
	private const string AnniversaryRoute = Route + "/on-this-day";

	private static BlogFeedEntry Article(string id, string published, bool dated = true, params string[] tags)
	{
		return new()
		{
			EntryIdentity = id,
			CanonicalUrl = $"https://example.org/{id}",
			Title = id,
			PublishedAtUtc = DateTimeOffset.Parse(published),
			HasPublicationDate = dated,
			Tags = tags
		};
	}

	[Fact]
	public async Task PreviewsMostRecentLocalAnniversary_GivenMixedFeed()
	{
		_feed.ReadEntriesAsync(Feed, Arg.Any<CancellationToken>()).Returns([
			Article("earlier", "2020-04-22T15:00:00Z"),
			Article("today", "2026-04-22T12:00:00Z"),
			Article("future", "2028-04-22T12:00:00Z"),
			Article("updated", "2025-04-23T03:15:00Z", false),
			Article("excluded", "2025-04-23T02:00:00Z", true, "Draft"),
			Article("different-day", "2025-04-22T01:00:00Z"),
			Article("winner", "2025-04-23T00:15:00Z", true, "dotnet")
		]);

		using var response = await _client.PostAsJsonAsync(AnniversaryRoute,
			new { previewDate = "2026-04-22", excludeTags = new[] { "draft" } });

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var result = (await response.Content.ReadFromJsonAsync<OnThisDayResponse>()).ShouldNotBeNull();
		result.Status.ShouldBe("Preview");
		result.DryRun.ShouldBeTrue();
		result.PublishedDate.ShouldBe(new DateOnly(2025, 4, 22));
		result.SelectedTitle.ShouldBe("winner");
		result.Text.ShouldBe("On this day in 2025 (1 year ago)\n\nwinner\nhttps://example.org/winner");
		var platform = result.Results.Single();
		platform.ShortenedText.ShouldNotBeNull().ShouldContain("#dotnet");
		platform.ImagePreviews.ShouldNotBeNull().Single().AltText.ShouldBe("winner — example.org");
		await _platform.DidNotReceiveWithAnyArgs().PostAsync(default!, default!, default);
		_records.ShouldBeEmpty();
	}

	[Theory]
	[InlineData("2028-02-29", "Preview")]
	[InlineData("2027-02-28", "NoMatch")]
	[InlineData("2027-03-01", "NoMatch")]
	[InlineData("2024-02-29", "NoMatch")]
	public async Task MatchesOnlyExactPriorLeapDays_GivenFebruary29Article(string date, string expected)
	{
		_feed.ReadEntriesAsync(Feed, Arg.Any<CancellationToken>()).Returns([Article("leap", "2024-02-29T16:00:00Z")]);

		using var response = await _client.PostAsJsonAsync(AnniversaryRoute, new { previewDate = date });

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var result = (await response.Content.ReadFromJsonAsync<OnThisDayResponse>()).ShouldNotBeNull();
		result.Status.ShouldBe(expected);
		if (expected == "NoMatch")
		{
			result.Results.ShouldBeEmpty();
			_history.ReceivedCalls().ShouldBeEmpty();
		}
		_records.ShouldBeEmpty();
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task SharesCooldownAndHistory_GivenPreviousArchiveDelivery(bool anniversaryFirst)
	{
		var today = DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);
		const int Year = 2020;
		_feed.ReadEntriesAsync(Feed, Arg.Any<CancellationToken>())
			.Returns([Article("post", $"{Year}-{today:MM-dd}T12:00:00Z")]);
		var archive = Route + "/rss-random";
		using var sent = await _client.PostAsJsonAsync(anniversaryFirst ? AnniversaryRoute : archive,
			new { feedUrl = Feed, dryRun = false, timeZoneId = "UTC" });

		sent.StatusCode.ShouldBe(HttpStatusCode.OK);
		var post = _records.Single();
		post.Source.ShouldBe(anniversaryFirst ? "on-this-day" : "rss-random");
		post.ArchiveEntryIdentity.ShouldNotBeNullOrEmpty();
		using var excluded = await _client.PostAsJsonAsync(anniversaryFirst ? archive : AnniversaryRoute,
			new { feedUrl = Feed, dryRun = true, timeZoneId = "UTC" });
		if (anniversaryFirst)
		{
			excluded.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
		}
		else
		{
			(await excluded.Content.ReadFromJsonAsync<OnThisDayResponse>())!.Status.ShouldBe("Cooldown");
		}
		await _platform.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
	}

	[Fact]
	public async Task RejectsBadInputsBeforeReadingFeed_GivenInvalidRequests()
	{
		foreach (var request in new object[]
		{
			new { timeZoneId = "No/Such_Zone" },
			new { previewDate = "2024-06-01", dryRun = false },
			new { cooldownDays = -1 },
			new { excludeTags = new[] { "" } },
			new { feedUrl = "file:///tmp/test" },
			new { platforms = new[] { "unsupported" } }
		})
		{
			using var response = await _client.PostAsJsonAsync(AnniversaryRoute, request);
			response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		}
		_client.DefaultRequestHeaders.Clear();
		using var anonymous = await _client.PostAsJsonAsync(AnniversaryRoute, new { });
		anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		_feed.ReceivedCalls().ShouldBeEmpty();
	}

	[Fact]
	public async Task RejectsUnavailableTarget_GivenPartlyConfiguredPlatforms()
	{
		using var response = await _client.PostAsJsonAsync(AnniversaryRoute,
			new { platforms = new[] { "mastodon", "bluesky" }, dryRun = false });

		response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
		_feed.ReceivedCalls().ShouldBeEmpty();
		_records.ShouldBeEmpty();
	}
}
