using BarretApi.Core.Models;
using NSubstitute;
using Shouldly;

namespace BarretApi.Core.UnitTests.Services;

public sealed partial class JobDispatcher_PlatformRetries_Tests
{
	[Fact]
	public async Task FiltersBeforeReserving_GivenCombinedFeedCriteria()
	{
		var article = new BlogFeedEntry
		{
			EntryIdentity = "good", CanonicalUrl = "https://example.org/good", Title = "Post",
			Summary = "Explore .NET Aspire", Authors = ["Alice"], Categories = ["Development"], PublishedAtUtc = DateTimeOffset.UtcNow
		};
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([article, Entry("other")]);
		var filter = new FeedFilter { IncludeAuthors = ["alice"], IncludeKeywords = ["nothing", "aspire"], IncludeCategories = ["DEVELOPMENT"] };
		var result = await PromotionService(false).RunAsync(policy: new(filter));

		result.EntriesFiltered.ShouldBe(1);
		result.NewPostsSucceeded.ShouldBe(1);
		(filter with { ExcludeAuthors = ["Alice"] }).Matches(article).ShouldBeFalse();
		(filter with { ExcludeKeywords = ["EXPLORE"] }).Matches(article).ShouldBeFalse();
		(filter with { ExcludeCategories = ["Development"] }).Matches(article).ShouldBeFalse();
		await _promotions.ReceivedWithAnyArgs(1).TryReserveAsync(default!, default);
	}

	[Theory]
	[InlineData(true, 1, 1)]
	[InlineData(true, 4, 0)]
	[InlineData(false, 1, 0)]
	public async Task UsesPerFeedOverrides_GivenPendingReminder(bool enabled, int delay, int expected)
	{
		var entry = Entry("one");
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([entry]);
		var tracked = new BlogPostPromotionRecord
		{
			EntryIdentity = "one", CanonicalUrl = entry.CanonicalUrl, Title = "one", FeedUrl = "https://example.org/feed",
			PublishedAtUtc = entry.PublishedAtUtc, InitialPostStatus = PostAttemptStatus.Succeeded,
			InitialPostSucceededAtUtc = DateTimeOffset.UtcNow.AddHours(-2)
		};
		_promotions.GetByEntryIdentityAsync("one", Arg.Any<CancellationToken>()).Returns(tracked);
		_promotions.GetAllAsync(Arg.Any<CancellationToken>()).Returns([tracked]);
		_downloads.DownloadAsync(Arg.Any<ImageUrl>(), Arg.Any<CancellationToken>())
			.Returns(new ImageData { Content = [1], AltText = "Hero", ContentType = "image/jpeg" });

		var result = await PromotionService(!enabled).RunAsync(policy: new(new FeedFilter { IncludeKeywords = ["one"] }, enabled, delay));

		result.ReminderPostsSucceeded.ShouldBe(expected);
	}
}
