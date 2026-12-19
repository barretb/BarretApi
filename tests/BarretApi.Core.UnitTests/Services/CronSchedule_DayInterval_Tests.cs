using BarretApi.Core.Services;
using Shouldly;

namespace BarretApi.Core.UnitTests.Services;

public sealed class CronSchedule_DayInterval_Tests
{
	private const string Eastern = "America/New_York";
	private const string SatelliteSchedule = "@every 3d from 2026-12-19T16:00";

	[Fact]
	public void KeepsFourPmEasternEveryThirdDay_AcrossMonthsLeapDayAndDaylightSavingChanges()
	{
		var zone = TimeZoneInfo.FindSystemTimeZoneById(Eastern);
		var start = new DateTime(2026, 12, 19, 16, 0, 0, DateTimeKind.Unspecified);
		CronSchedule.TryParse(SatelliteSchedule, Eastern, out var schedule, out var error).ShouldBeTrue(error);
		var cursor = new DateTimeOffset(2026, 12, 19, 3, 0, 0, TimeSpan.Zero);

		for (var day = 0; day < 1461; day += 3)
		{
			var next = schedule!.GetNextOccurrence(cursor);

			next.ShouldNotBeNull();
			next.Value.Offset.ShouldBe(TimeSpan.Zero);
			TimeZoneInfo.ConvertTime(next.Value, zone).DateTime.ShouldBe(start.AddDays(day));
			cursor = next.Value;
		}
	}

	[Fact]
	public void PreservesTheOriginalCadence_GivenLateCompletionAfterNewYear()
	{
		CronSchedule.TryParse(SatelliteSchedule, Eastern, out var schedule, out var error).ShouldBeTrue(error);

		var next = schedule!.GetNextOccurrence(new DateTimeOffset(2027, 1, 2, 5, 30, 0, TimeSpan.Zero));

		next.ShouldBe(new DateTimeOffset(2027, 1, 3, 21, 0, 0, TimeSpan.Zero));
	}

	[Fact]
	public void WaitsUntilTheFirstLocalDate_GivenAFutureStartAcrossTheUtcDateBoundary()
	{
		CronSchedule.TryParse("@every 2d from 2028-02-29T23:45", Eastern, out var schedule, out var error).ShouldBeTrue(error);

		var next = schedule!.GetNextOccurrence(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

		next.ShouldBe(new DateTimeOffset(2028, 3, 1, 4, 45, 0, TimeSpan.Zero));
	}

	[Theory]
	[InlineData("@every 0d from 2026-12-19T16:00")]
	[InlineData("@every 367d from 2026-12-19T16:00")]
	[InlineData("@every 3h from 2026-12-19T16:00")]
	[InlineData("@every 3d from 2026-02-29T16:00")]
	[InlineData("@every 3d from 2026-12-19T24:00")]
	[InlineData("@every 3d")]
	public void RejectsMalformedIntervals_GivenInvalidExpression(string expression)
	{
		var valid = CronSchedule.TryParse(expression, Eastern, out var schedule, out var cronError, out var zoneError);

		valid.ShouldBeFalse();
		schedule.ShouldBeNull();
		cronError.ShouldNotBeNull().ShouldContain("@every");
		zoneError.ShouldBeNull();
	}
}
