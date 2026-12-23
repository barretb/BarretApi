using BarretApi.Core.Configuration;
using BarretApi.Core.Models;
using BarretApi.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;

namespace BarretApi.Integration.Tests;

public sealed class PublishingRuleStore_TrySaveAsync_Tests
{
	// Run explicitly against a disposable Azurite instance on the standard loopback ports.
	[Fact(Explicit = true)]
	public async Task CommitsOnlyOneSlotAndLink_GivenCompetingWorkers()
	{
		var ct = TestContext.Current.CancellationToken;
		var options = Options.Create(new JobSchedulerOptions
		{
			TableStorage = new() { ConnectionString = "UseDevelopmentStorage=true", PartitionKey = Guid.NewGuid().ToString("N") }
		});
		AzureTableScheduledJobRepository Worker()
		{
			return new(options, NullLogger<AzureTableScheduledJobRepository>.Instance);
		}
		var first = Worker();
		var second = Worker();
		var initial = await first.ReadAsync(ct);
		var state = initial with { Rules = new(15, 7) };
		(await first.TrySaveAsync(state, null, null, ct)).ShouldBeTrue();
		(await second.TrySaveAsync(initial, null, null, ct)).ShouldBeFalse();
		state = await second.ReadAsync(ct);
		var a = new PublishingSlot("a", DateTimeOffset.UtcNow);
		var b = new PublishingSlot("b", DateTimeOffset.UtcNow);

		var results = await Task.WhenAll(
			first.TrySaveAsync(state with { Last = a }, "url-a", new("url-a", null, a), ct),
			second.TrySaveAsync(state with { Last = b }, "url-b", new("url-b", null, b), ct));

		results.Count(r => r).ShouldBe(1);
		var restarted = Worker();
		var saved = await restarted.ReadAsync(ct);
		saved.Rules.ShouldBe(new PublishingRules(15, 7));
		saved.Last.ShouldBe(results[0] ? a : b);
		var key = "url-" + saved.Last!.Id;
		(await restarted.FindAsync(key, ct))!.Slot.ShouldBe(saved.Last);
		(await restarted.FindAsync(results[0] ? "url-b" : "url-a", ct)).ShouldBeNull();
		(await restarted.GetAllAsync(ct)).ShouldBeEmpty();
		(await restarted.TrySaveAsync(saved with { Last = null }, key, null, ct)).ShouldBeTrue();
		(await first.FindAsync(key, ct)).ShouldBeNull();
	}
}
