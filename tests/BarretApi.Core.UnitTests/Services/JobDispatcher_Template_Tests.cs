using BarretApi.Core.Models;
using NSubstitute;
using Shouldly;

namespace BarretApi.Core.UnitTests.Services;

public sealed partial class JobDispatcher_PlatformRetries_Tests
{
	[Fact]
	public async Task PreservesOverridesAndCountsOnePublication_GivenTemplatedJob()
	{
		var gate = CreateGate();
		await gate.MergeTemplatesAsync(new()
		{
			["feed"] = new(Default: new("{title} {url}", ["news"]),
				Bluesky: new("Read {title}", ["blog"], []))
		}, default);
		_job.TemplateName = "feed";
		_feed.ReadEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([Entry("article")]);
		SetResults(_mastodon, "RATE_LIMITED", null);

		await FeedDispatcher(gate: gate).RunDueJobsAsync();

		var blue = _history.Single(p => p.Results.Single().Platform == "bluesky");
		blue.Text.ShouldBe("Read article");
		blue.Hashtags.ShouldBe(["blog"]);
		blue.ImageCount.ShouldBe(0);
		var others = _history.Where(p => p.Results.Single().Platform == "mastodon").ToList();
		others.Count.ShouldBe(2);
		others.ShouldAllBe(p => p.Text == "article https://example.org/article" && p.ImageCount == 1);
		_history.Select(p => p.PublicationId).Distinct().Count().ShouldBe(1);
		await _blue.ReceivedWithAnyArgs(1).PostAsync(default!, default!, default);
		(await gate.ReadAsync(default)).HoldReason(_clock.GetUtcNow()).ShouldBe("Spacing");
	}

	[Fact]
	public async Task FailsBeforeSelectingContent_GivenMissingTemplate()
	{
		var gate = CreateGate();
		_job.TemplateName = "missing";
		await Dispatcher(gate: gate).RunDueJobsAsync();

		_job.LastRunStatus.ShouldBe(JobRunStatus.Failed);
		_history.ShouldBeEmpty();
		(await gate.ReadAsync(default)).Last.ShouldBeNull();
	}

	[Fact]
	public void RejectsUnsupportedFieldsAndInsecureImages_GivenTemplate()
	{
		new PublishingTemplate(Default: new("{oops}")).Validate().ShouldNotBeNull();
		new PublishingTemplate(Bluesky: new(Images: [new() { Url = "http://example.org/a", AltText = "a" }])).Validate().ShouldNotBeNull();
	}
}
