using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;

namespace BarretApi.Infrastructure.UnitTests.Services;

public sealed class SmtpEmailNotificationService_SendPostFailureNotificationAsync_Tests
{
	[Theory]
	[InlineData(false, EmailDeliveryStatus.Disabled)]
	[InlineData(true, EmailDeliveryStatus.Failed)]
	public async Task DistinguishesDisabledFromFailed_GivenInvalidRecipient(bool enabled, EmailDeliveryStatus expected)
	{
		var limiter = new InMemoryEmailRateLimiter(TimeProvider.System);
		var service = CreateService(enabled, limiter);

		var result = await service.SendPostFailureNotificationAsync("job:daily", new FailureEmailDetails("Simulated failure"));

		result.ShouldBe(expected);
		(await limiter.TrySendAsync("job:daily", _ => Task.CompletedTask)).ShouldBeTrue();
	}

	[Fact]
	public async Task SuppressesBeforeBuildingMessage_GivenRepeatedJobFailureButNotTest()
	{
		var limiter = new InMemoryEmailRateLimiter(TimeProvider.System);
		var service = CreateService(true, limiter);
		await limiter.TrySendAsync("job:youtube", _ => Task.CompletedTask);
		var error = new FailureEmailDetails("503 Service Unavailable");

		var repeat = await service.SendPostFailureNotificationAsync("job:youtube", error);
		var test = await service.SendPostFailureNotificationAsync("job:youtube", error with { TestNotice = "Test" });
		var other = await service.SendPostFailureNotificationAsync("job:blog", error);

		repeat.ShouldBe(EmailDeliveryStatus.Suppressed);
		// The invalid recipient proves that only these two reached the sender.
		test.ShouldBe(EmailDeliveryStatus.Failed);
		other.ShouldBe(EmailDeliveryStatus.Failed);
	}

	private static SmtpEmailNotificationService CreateService(bool enabled, IEmailRateLimiter limiter)
	{
		var options = Options.Create(new EmailOptions
		{
			Enabled = enabled,
			SmtpHost = "127.0.0.1",
			Username = "test",
			Password = "test",
			FromAddress = "sender@example.invalid",
			FromName = "Test",
			ToAddress = "invalid address"
		});
		return new SmtpEmailNotificationService(options, limiter,
			Substitute.For<IEmailRetryLinkFactory>(), NullLogger<SmtpEmailNotificationService>.Instance);
	}
}
