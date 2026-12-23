using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using BarretApi.Core.Services.Jobs;
using NSubstitute;
using Shouldly;

namespace BarretApi.Core.UnitTests.Services;

public sealed partial class JobDispatcher_PlatformRetries_Tests
{
	private readonly IGitHubActivityReader _activity = Substitute.For<IGitHubActivityReader>();
	private readonly IEarthObservatoryReader _earth = Substitute.For<IEarthObservatoryReader>();
	private readonly ISourcePublicationClaims _claims = Substitute.For<ISourcePublicationClaims>();

	private SourcePostService Sources()
	{
		return new(_activity, _earth, _claims, _service, _clock);
	}

	[Fact]
	public async Task UsesLastCompletedMondayWeek_GivenJanuaryPreview()
	{
		_clock.GetUtcNow().Returns(new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero));
		var command = new SourcePostCommand { Repositories = ["a/b"], DryRun = true };
		_activity.ReadAsync("a/b", new DateTimeOffset(2025, 12, 29, 0, 0, 0, TimeSpan.Zero),
			_clock.GetUtcNow(), Arg.Any<CancellationToken>()).Returns(new RepositoryActivity("a/b", 100, 1, "v1", true, false));

		var result = await Sources().RunAsync(SourcePostCommand.GitHub, command, null, default);

		result.Status.ShouldBe("Preview");
		result.Text.ShouldNotBeNull().ShouldContain("100+ commits · 1 merged PR · released v1");
		result.Key.ShouldNotBeNullOrWhiteSpace();
		await _claims.DidNotReceiveWithAnyArgs().TryClaimAsync(default!, default!, default);
		_history.ShouldBeEmpty();
	}

	[Fact]
	public async Task RejectsChangedAndAlreadyClaimedImages_GivenManualRequest()
	{
		CreateGate();
		var now = _clock.GetUtcNow();
		_earth.LatestAsync(Arg.Any<CancellationToken>()).Returns(new EarthImage("Ocean", "https://science.nasa.gov/earth/earth-observatory/ocean",
			"Blue", now, new ImageUrl { Url = "https://science.nasa.gov/ocean.jpg", AltText = "Water" }));
		var service = Sources();
		var preview = await service.RunAsync(SourcePostCommand.Nasa, new() { DryRun = true }, null, default);

		var changed = await service.RunAsync(SourcePostCommand.Nasa, new(), "old", default);
		var duplicate = await service.RunAsync(SourcePostCommand.Nasa, new(), preview.Key, default);

		preview.Status.ShouldBe("Preview");
		changed.Status.ShouldBe("PreviewChanged");
		duplicate.Status.ShouldBe("AlreadyClaimed");
		await _claims.ReceivedWithAnyArgs(1).TryClaimAsync(default!, default!, default);
		_history.ShouldBeEmpty();
	}

	[Theory]
	[InlineData(0, 0)]
	[InlineData(5, 1)]
	public async Task PublishesOnlyActiveWeeks_GivenScheduledRoundup(int commits, int expected)
	{
		var gate = CreateGate();
		_job.JobType = SourcePostCommand.GitHub;
		_job.ArgumentsJson = """{"repositories":["a/b"]}""";
		_activity.ReadAsync("a/b", Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
			.Returns(new RepositoryActivity("a/b", commits, 0, null, false, false));
		_claims.TryClaimAsync(_job.JobType, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);

		await Dispatcher(new SourcePostJobHandler(_job.JobType, Sources()), gate).RunDueJobsAsync();

		_job.LastRunStatus.ShouldBe(JobRunStatus.Succeeded);
		await _claims.ReceivedWithAnyArgs(expected).TryClaimAsync(default!, default!, default);
		_history.Count.ShouldBe(expected);
	}

	[Theory]
	[InlineData("github-roundup", "{}")]
	[InlineData("github-roundup", "{\"repositories\":[\"a/b\",\"A/B\"]}")]
	[InlineData("github-roundup", """{"repositories":["https://example.com"]}""")]
	[InlineData("earth-observatory", """{"repositories":["a/b"]}""")]
	[InlineData("earth-observatory", """{"dryRuns":true}""")]
	public void RejectsInvalidArguments_GivenSourceJob(string type, string json)
	{
		SourcePostJobHandler.ValidateArguments(type, json).ShouldNotBeNull();
	}
}
