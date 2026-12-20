using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using NSubstitute;
using Shouldly;

namespace BarretApi.Core.UnitTests.Services;

public sealed class TestFailureNotificationService_SendAsync_Tests
{
	[Fact]
	public async Task SendsOneSimulatedAlertWithBothRetryPaths_GivenTestRequest()
	{
		var email = Substitute.For<IEmailNotificationService>();
		var service = new TestFailureNotificationService(email);
		using var cancellation = new CancellationTokenSource();
		string? body = null;
		email.SendPostFailureNotificationAsync("job:[TEST] Power Automate Tip of the Day", Arg.Do<FailureEmailDetails>(details => body = details.ToPlainText()),
			Arg.Is<IDictionary<string, string>>(c => c != null && c["RunId"] == "test-email-only" && c["Attempts"] == "3"),
			cancellation.Token).Returns(EmailDeliveryStatus.Accepted);

		var result = await service.SendAsync(cancellation.Token);

		result.ShouldBe(EmailDeliveryStatus.Accepted);
		email.ReceivedCalls().Count().ShouldBe(1);
		body.ShouldNotBeNull().ShouldStartWith("TEST ONLY.");
		body.ShouldContain("No social posts were attempted.");
		body.ShouldContain("POST /api/social-posts/history/0000000000000000000-00000000000000000000000000000000/retry");
		body.ShouldContain("mastodon (RATE_LIMITED)");
		body.ShouldContain("""{"platforms":["mastodon"]}""");
		body.ShouldContain("linkedin (PLATFORM_ERROR)");
		body.ShouldContain("""{"platforms":["linkedin"],"confirmNotPublished":true}""");
		body.ShouldNotContain("bluesky");
	}
}
