using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using NSubstitute;
using Shouldly;

namespace BarretApi.Core.UnitTests.Services;

public sealed class LinkedInExpiryMonitor_CheckAsync_Tests
{
	[Theory]
	[InlineData(169, 0, null)]
	[InlineData(168, 0, "7 days")]
	[InlineData(25, 0, "7 days")]
	[InlineData(24, 0, "24 hours")]
	[InlineData(0, 0, null)]
	[InlineData(1, 300, null)]
	[InlineData(1, 160, "7 days")]
	[InlineData(-1, 12, "24 hours")]
	[InlineData(72, 1, "7 days")]
	public async Task ChoosesOneWarning_GivenAuthorizationLifetime(int accessHours, int refreshHours, string? window)
	{
		var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
		var clock = Substitute.For<TimeProvider>();
		clock.GetUtcNow().Returns(now);
		var store = Substitute.For<ILinkedInTokenStore>();
		store.GetTokensAsync().Returns(new LinkedInTokenRecord
		{
			AccessToken = "private-access",
			RefreshToken = refreshHours == 0 ? "" : "private-refresh",
			AccessTokenExpiresAtUtc = now.AddHours(accessHours),
			RefreshTokenExpiresAtUtc = refreshHours == 0 ? now.AddDays(365) : now.AddHours(refreshHours)
		});
		var mail = Substitute.For<IEmailNotificationService>();
		var monitor = new LinkedInExpiryMonitor(store, mail, clock);

		await monitor.CheckAsync(default);

		if (window is null)
		{
			mail.ReceivedCalls().ShouldBeEmpty();
			return;
		}

		var expiry = now.AddHours(Math.Max(accessHours, refreshHours));
		var args = mail.ReceivedCalls().ShouldHaveSingleItem().GetArguments();
		args[0].ShouldBe($"linkedin-expiry:{expiry.UtcTicks}:{window}");
		args[2].ShouldBe(expiry);
		var report = await ((Func<CancellationToken, Task<EmailReport>>)args[1]!)(default);
		report.Subject.ShouldContain(window);
		report.ReconnectLinkedIn.ShouldBeTrue();
		string.Join(" ", report.Sections.SelectMany(s => s.Lines)).ShouldNotContain("private");
	}
}
