using BarretApi.Core.Configuration;
using BarretApi.Core.Models;
using BarretApi.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;

namespace BarretApi.Integration.Tests;

public sealed class AzureTableScheduledJobRepository_TryRestoreAsync_Tests
{
	private static AzureTableScheduledJobRepository Store()
	{
		var options = Options.Create(new JobSchedulerOptions
		{
			TableStorage = new() { ConnectionString = "UseDevelopmentStorage=true", PartitionKey = Guid.NewGuid().ToString("N") }
		});
		return new(options, NullLogger<AzureTableScheduledJobRepository>.Instance);
	}

	private static ScheduledJobRecord Job(string name)
	{
		return new()
		{
			Name = name, DisplayName = name, JobType = "earth-observatory", CronExpression = "0 15 * * *",
			CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, TemplateName = "news"
		};
	}

	[Fact(Explicit = true)]
	public async Task RollsBackEntireBatch_GivenConcurrentJobChange()
	{
		var ct = TestContext.Current.CancellationToken;
		var store = Store();
		(await store.TryRestoreAsync([Job("daily")], ct)).ShouldBeTrue();
		var stale = (await store.GetByNameAsync("daily", ct)).ShouldNotBeNull();
		stale.TemplateName.ShouldBe("news");
		var current = (await store.GetByNameAsync("daily", ct)).ShouldNotBeNull();
		current.TemplateName = null;
		(await store.TryRestoreAsync([current], ct)).ShouldBeTrue();

		var restored = await store.TryRestoreAsync([Job("second"), stale], ct);

		restored.ShouldBeFalse();
		(await store.GetByNameAsync("second", ct)).ShouldBeNull();
		(await store.GetByNameAsync("daily", ct)).ShouldNotBeNull().TemplateName.ShouldBeNull();
	}

	[Fact(Explicit = true)]
	public async Task GrantsOneClaim_GivenConcurrentPublicationRequests()
	{
		var ct = TestContext.Current.CancellationToken;
		var store = Store();

		var claims = await Task.WhenAll(store.TryClaimAsync("earth-observatory", "article", ct),
			store.TryClaimAsync("earth-observatory", "article", ct));

		claims.Count(c => c).ShouldBe(1);
		(await store.GetAllAsync(ct)).ShouldBeEmpty();
	}
}
