using BarretApi.Core.Models;
using BarretApi.Infrastructure.Services;
using Shouldly;

namespace BarretApi.Infrastructure.UnitTests.Services;

public sealed class AzureTablePostHistoryRepository_Tests
{
	[Fact]
	public void PreservesUnicodeAndSegments_GivenLargeHistoryRecord()
	{
		var post = new PostHistoryDetails
		{
			Id = "history-id",
			AttemptedAtUtc = DateTimeOffset.UtcNow,
			CompletedAtUtc = DateTimeOffset.UtcNow,
			Kind = "Automated",
			Source = "rss-promotion",
			Status = "Partial",
			RetryOfId = "parent",
			RetryBlob = "private/blob",
			RetryablePlatforms = [],
			Hashtags = ["dotnet"],
			Text = new string('星', 10000),
			Job = new PostingJobDetails("blog", "run", "Scheduled", 1),
			Results = [new PostDeliveryDetails
			{
				Platform = "bluesky", Success = false, ErrorCode = "RATE_LIMITED",
				Segments = [new PostDeliveryDetails { Platform = "bluesky", Success = true,
					PublishedText = new string('星', 10000), PostId = "root" }]
			}]
		};

		var entity = AzureTablePostHistoryRepository.ToEntity(post, "test");
		var restored = AzureTablePostHistoryRepository.FromEntity(entity);

		entity.GetInt32("Chunks").GetValueOrDefault().ShouldBeGreaterThan(1);
		entity.GetBoolean("HasBluesky").ShouldBe(true);
		restored.Text.ShouldBe(post.Text);
		restored.Job.ShouldBe(post.Job);
		restored.RetryBlob.ShouldBe(post.RetryBlob);
		restored.RetryOfId.ShouldBe(post.RetryOfId);
		restored.RetryablePlatforms.ShouldNotBeNull().ShouldBeEmpty();
		System.Text.Json.JsonSerializer.Serialize(restored).ShouldNotContain("private/blob");
		restored.Results.Single().Segments!.Single().PostId.ShouldBe("root");
	}

	[Fact]
	public void EscapesFilterValues_GivenUserInput()
	{
		var query = new PostHistoryQuery { JobName = "foo' or Status eq 'bar", Platform = "Mastodon" };

		var filter = AzureTablePostHistoryRepository.BuildFilter(query, "tenant");

		filter.ShouldContain("JobName eq 'foo'' or status eq ''bar'");
		filter.ShouldContain("HasMastodon eq true");
	}
}
