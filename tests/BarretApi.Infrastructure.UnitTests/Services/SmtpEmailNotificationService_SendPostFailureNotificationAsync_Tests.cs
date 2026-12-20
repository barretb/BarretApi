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
		var service = new SmtpEmailNotificationService(options, Substitute.For<IEmailRateLimiter>(),
			Substitute.For<IEmailRetryLinkFactory>(), NullLogger<SmtpEmailNotificationService>.Instance);

		var result = await service.SendPostFailureNotificationAsync("job:[TEST]", new FailureEmailDetails("Simulated failure"));

		result.ShouldBe(expected);
	}
}
