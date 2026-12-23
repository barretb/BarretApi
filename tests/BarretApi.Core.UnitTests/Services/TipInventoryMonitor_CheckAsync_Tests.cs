using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;

namespace BarretApi.Core.UnitTests.Services;

public sealed class TipInventoryMonitor_CheckAsync_Tests
{
	private readonly IScheduledJobRepository _jobs = Substitute.For<IScheduledJobRepository>();
	private readonly ITipOfDayRepository _tips = Substitute.For<ITipOfDayRepository>();
	private readonly IEmailNotificationService _email = Substitute.For<IEmailNotificationService>();
	private readonly FakeTimeProvider _clock = new();

	private TipInventoryMonitor CreateMonitor(int threshold = 7)
	{
		var options = Options.Create(new TipOfDayOptions { RepostCooldownDays = 45, InventoryWarningThreshold = threshold });
		return new TipInventoryMonitor(_jobs, _tips, options, _email, _clock, NullLogger<TipInventoryMonitor>.Instance);
	}

	private static ScheduledJobRecord Job(string arguments, bool enabled = true, string type = "tip-of-day")
	{
		return new ScheduledJobRecord
		{
			Name = "daily",
			DisplayName = "Daily",
			CronExpression = "0 8 * * *",
			JobType = type,
			IsEnabled = enabled,
			ArgumentsJson = arguments
		};
	}

	[Theory]
	[InlineData(0, 0, true)]
	[InlineData(1, 0, false)]
	[InlineData(7, 7, true)]
	[InlineData(8, 7, false)]
	public async Task WarnsOnlyForEligibleShortages_GivenDuplicateAndInactiveCategories(int count, int threshold, bool warn)
	{
		_jobs.GetAllAsync().Returns([
			Job("""{"category":42}"""), Job("{}"), Job("""{"category":"paused"}""", false),
			Job("""{"category":"other"}""", type: "rss-promotion"),
			Job("""{"Category":"  C#/.NET  "}"""), Job("""{"category":"c#/.net"}""")
		]);
		var cutoff = _clock.GetUtcNow().AddDays(-45);
		var records = Enumerable.Range(0, count).Select(i => new TipOfDayRecord
		{
			TipId = i.ToString(),
			Category = "C#/.NET",
			Tip = "Private tip"
		}).ToList();
		_tips.GetEligibleByCategoryAsync("C#/.NET", cutoff).Returns(records);

		await CreateMonitor(threshold).CheckAsync(default);

		await _tips.Received(1).GetEligibleByCategoryAsync("C#/.NET", cutoff);
		_tips.ReceivedCalls().Count().ShouldBe(1);
		if (!warn)
		{
			_email.ReceivedCalls().ShouldBeEmpty();
			return;
		}

		var args = _email.ReceivedCalls().ShouldHaveSingleItem().GetArguments();
		args[0]!.ToString()!.ShouldMatch("^tip-inventory:[A-F0-9]{64}$");
		args[2].ShouldBe(_clock.GetUtcNow().AddDays(1));
		var report = await ((Func<CancellationToken, Task<EmailReport>>)args[1]!)(default);
		report.Sections.Single().Heading.ShouldBe("C#/.NET");
		var text = string.Join(" ", report.Sections.Single().Lines);
		text.ShouldContain($"remaining · {count}");
		text.ShouldNotContain("Private tip");
	}

	[Fact]
	public async Task SkipsStorage_GivenDisabledThreshold()
	{
		await CreateMonitor(-1).CheckAsync(default);

		_jobs.ReceivedCalls().ShouldBeEmpty();
		_tips.ReceivedCalls().ShouldBeEmpty();
		_email.ReceivedCalls().ShouldBeEmpty();
	}
}
