using BarretApi.Core.Models;
using Shouldly;

namespace BarretApi.Core.UnitTests.Services;

public sealed class PublishingState_HoldReason_Tests
{
	[Theory]
	[InlineData("2026-01-02T02:59:59Z", null)]
	[InlineData("2026-01-02T03:00:00Z", "QuietHours")]
	[InlineData("2026-01-02T12:00:00Z", null)]
	[InlineData("2026-07-02T02:00:00Z", "QuietHours")]
	[InlineData("2026-07-02T11:00:00Z", null)]
	[InlineData("2026-11-01T05:30:00Z", "QuietHours")]
	[InlineData("2026-11-01T06:30:00Z", "QuietHours")]
	[InlineData("2026-03-08T10:59:59Z", "QuietHours")]
	[InlineData("2026-03-08T11:00:00Z", null)]
	public void UsesLocalTime_GivenOvernightWindow(string utc, string? reason)
	{
		var state = new PublishingState(new(QuietStart: new(22, 0), QuietEnd: new(7, 0), TimeZoneId: "America/New_York"));

		state.HoldReason(DateTimeOffset.Parse(utc)).ShouldBe(reason);
	}

	[Fact]
	public void RechecksRemainingRules_GivenExpiredPause()
	{
		var now = DateTimeOffset.Parse("2026-09-01T10:00:00Z");
		var state = new PublishingState(new(15, 0, new(10, 0), new(10, 10)), now.AddMinutes(5), new("id", now));

		state.HoldReason(now).ShouldBe("Paused");
		state.HoldReason(now.AddMinutes(5)).ShouldBe("QuietHours");
		state.HoldReason(now.AddMinutes(10)).ShouldBe("Spacing");
		state.HoldReason(now.AddMinutes(15)).ShouldBeNull();
	}
}
