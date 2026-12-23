using BarretApi.Api.Features.Jobs;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using FastEndpoints;
using NSubstitute;
using Shouldly;

namespace BarretApi.Api.UnitTests.Features.Jobs;

public sealed class RestoreSchedulerEndpoint_HandleAsync_Tests
{
	private readonly IScheduledJobRepository _jobs = Substitute.For<IScheduledJobRepository>();
	private readonly IPublishingRuleStore _rules = Substitute.For<IPublishingRuleStore>();
	private readonly SaveJobRequest _definition = new() { Name = "feed", JobType = "rss-promotion", CronExpression = "0 8 * * *", IsEnabled = true };

	private RestoreSchedulerEndpoint Create()
	{
		var handler = Substitute.For<IScheduledJobHandler>();
		handler.JobType.Returns("rss-promotion");
		return Factory.Create<RestoreSchedulerEndpoint>(_jobs, new JobHandlerRegistry([handler]),
			new PublishingGate(_rules, TimeProvider.System), TimeProvider.System);
	}

	[Fact]
	public async Task ReportsOnly_GivenDefaultRestore()
	{
		var endpoint = Create();
		await endpoint.HandleAsync(new() { Backup = new(1, DateTimeOffset.UtcNow, [_definition], new()) }, default);

		endpoint.Response.Create.ShouldBe(["feed"]);
		endpoint.Response.Enabled.ShouldBeEmpty();
		await _jobs.DidNotReceiveWithAnyArgs().TryRestoreAsync(default!, default);
	}

	[Fact]
	public async Task RejectsEntireBatch_GivenDuplicateName()
	{
		var endpoint = Create();
		await endpoint.HandleAsync(new() { DryRun = false, Backup = new(1, DateTimeOffset.UtcNow, [_definition, _definition], new()) }, default);

		endpoint.HttpContext.Response.StatusCode.ShouldBe(400);
		await _jobs.DidNotReceiveWithAnyArgs().TryRestoreAsync(default!, default);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ComputesFreshScheduleOnlyWhenRequested_GivenApply(bool enable)
	{
		IReadOnlyList<ScheduledJobRecord> saved = [];
		_jobs.TryRestoreAsync(Arg.Do<IReadOnlyList<ScheduledJobRecord>>(list => saved = list), Arg.Any<CancellationToken>()).Returns(true);
		var endpoint = Create();

		await endpoint.HandleAsync(new() { DryRun = false, RestoreEnabled = enable, Backup = new(1, DateTimeOffset.UtcNow, [_definition], new()) }, default);

		saved.Single().IsEnabled.ShouldBe(enable);
		saved.Single().NextRunUtc.HasValue.ShouldBe(enable);
		saved.Single().LastRunUtc.ShouldBeNull();
	}
}
