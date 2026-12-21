using System.Net;
using System.Net.Mail;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using BarretApi.Infrastructure.Services;
using NSubstitute;
using Shouldly;

namespace BarretApi.Infrastructure.UnitTests.Services;

public sealed class FailureEmailFormatter_CreateMessage_Tests
{
	[Fact]
	public async Task SeparatesRetryFromConfirmation_GivenSimulatedNotification()
	{
		var sender = Substitute.For<IEmailNotificationService>();
		var service = new TestFailureNotificationService(sender);
		await service.SendAsync(CancellationToken.None);
		var args = sender.ReceivedCalls().Single().GetArguments();
		var links = Substitute.For<IEmailRetryLinkFactory>();
		links.Create(Arg.Any<string>(), Arg.Any<PlatformFailure>(), true).Returns("https://example.org/#simulation");

		using var message = FailureEmailFormatter.CreateMessage((string)args[0]!, (FailureEmailDetails)args[1]!,
			(IDictionary<string, string>?)args[2], links);
		var html = WebUtility.HtmlDecode(ReadHtml(message));

		message.Subject.ShouldBe("BarretApi job alert — [TEST] Power Automate Tip of the Day");
		message.IsBodyHtml.ShouldBeFalse();
		message.Body.ShouldStartWith("TEST ONLY.");
		message.Body.ShouldNotContain("<div");
		html.ShouldContain("TEST ONLY.");
		html.ShouldContain("Preview retry for Mastodon");
		html.ShouldContain("Preview retry for LinkedIn");
		html.ShouldNotContain(">Review retry for");
		message.Body.ShouldNotContain("#simulation");
		html.ShouldContain("test-email-only");
		html.ShouldContain("X-Api-Key");
		html.ShouldContain("post.id");
		html.ShouldNotContain("Bluesky");
		var groups = html.Split("Verify before retrying");
		groups.Length.ShouldBe(2);
		groups[0].ShouldContain("RATE_LIMITED");
		groups[0].ShouldContain("""{"platforms":["mastodon"]}""");
		groups[0].ShouldNotContain("confirmNotPublished");
		groups[1].ShouldContain("PLATFORM_ERROR");
		groups[1].ShouldContain("verifying the post is absent");
		groups[1].ShouldContain("""{"platforms":["linkedin"],"confirmNotPublished":true}""");
	}

	[Theory]
	[InlineData(FailureAction.PublishedEvidence, "id", "Do not replay")]
	[InlineData(FailureAction.Unavailable, "id", "No history retry")]
	[InlineData(FailureAction.Unavailable, null, "Posting history ID unavailable")]
	public void OmitsRetryRequest_GivenNonReplayableFailure(FailureAction action, string? historyId, string guidance)
	{
		var details = new FailureEmailDetails("Failed")
		{
			Batches = [new("rss", 1, historyId, null, [new("bluesky", "PLATFORM_ERROR", action)])]
		};

		var links = Substitute.For<IEmailRetryLinkFactory>();
		using var message = FailureEmailFormatter.CreateMessage("job:daily", details, null, links);

		links.ReceivedCalls().ShouldBeEmpty();

		foreach (var body in new[] { message.Body, ReadHtml(message) })
		{
			body.ShouldContain(guidance);
			body.ShouldNotContain("/retry");
			body.ShouldNotContain("confirmNotPublished");
			body.ShouldNotContain("POST", Case.Sensitive);
		}
	}

	[Fact]
	public void KeepsManualRetryOnly_GivenUnavailableLink()
	{
		var links = Substitute.For<IEmailRetryLinkFactory>();
		links.Create(Arg.Any<string>(), Arg.Any<PlatformFailure>(), false).Returns((string?)null);
		var details = new FailureEmailDetails("Failed")
		{
			Batches = [new("rss", 1, "receipt", null, [new("mastodon", "RATE_LIMITED", FailureAction.Retry)])]
		};

		using var message = FailureEmailFormatter.CreateMessage("job:daily", details, null, links);
		var html = ReadHtml(message);

		html.ShouldContain("/api/social-posts/history/receipt/retry");
		html.ShouldNotContain("href=");
		html.ShouldNotContain("confirm in your browser");
	}

	[Fact]
	public void CreatesOnePrivateLinkPerPlatform_GivenTwoRetryableFailures()
	{
		var links = Substitute.For<IEmailRetryLinkFactory>();
		links.Create("receipt", Arg.Any<PlatformFailure>(), false)
			.Returns(c => "https://alerts.example.org/#" + c.Arg<PlatformFailure>().Platform);
		var details = new FailureEmailDetails("Failed")
		{
			Batches = [new("rss", 2, "receipt", null, [
				new("mastodon", "RATE_LIMITED", FailureAction.Retry),
				new("linkedin", "AUTH_FAILED", FailureAction.Retry)])]
		};

		using var message = FailureEmailFormatter.CreateMessage("job:daily", details, null, links);
		var html = ReadHtml(message);

		html.ShouldContain("Review retry for Mastodon");
		html.ShouldContain("Review retry for LinkedIn");
		html.ShouldContain("https://alerts.example.org/#mastodon");
		html.ShouldContain("https://alerts.example.org/#linkedin");
		html.ShouldContain("24 hours");
		html.ShouldContain("Do not forward");
		message.Body.ShouldNotContain("https://alerts.example.org/");
		links.Received(2).Create("receipt", Arg.Any<PlatformFailure>(), false);
	}

	[Fact]
	public void OffersOneReconnectLink_GivenRepeatedLinkedInAuthFailuresWithoutHistory()
	{
		const string url = "https://alerts.example.org/api/linkedin/reconnect";
		var links = Substitute.For<IEmailRetryLinkFactory>();
		links.CreateLinkedInReconnect().Returns(url);
		var failure = new PlatformFailure("linkedin", "AUTH_FAILED", FailureAction.Unavailable);
		var details = new FailureEmailDetails("Failed")
		{
			Batches = [new("rss", 1, null, null, [failure]), new("rss", 2, null, null, [failure])]
		};

		using var message = FailureEmailFormatter.CreateMessage("job:daily", details, null, links);
		var html = ReadHtml(message);

		html.Split(url).Length.ShouldBe(2);
		html.ShouldContain(">Reconnect LinkedIn</a>");
		html.ShouldNotContain("Review retry");
		message.Body.ShouldContain(url);
	}

	[Theory]
	[InlineData("linkedin", "PLATFORM_ERROR", null)]
	[InlineData("mastodon", "AUTH_FAILED", null)]
	[InlineData("linkedin", "AUTH_FAILED", "TEST ONLY")]
	public void OmitsReconnect_GivenUnrelatedOrSimulatedFailure(string platform, string code, string? notice)
	{
		var links = Substitute.For<IEmailRetryLinkFactory>();
		var details = new FailureEmailDetails("Failed")
		{
			TestNotice = notice,
			Batches = [new("rss", 1, null, null, [new(platform, code, FailureAction.Unavailable)])]
		};

		using var message = FailureEmailFormatter.CreateMessage("job:daily", details, null, links);

		links.DidNotReceive().CreateLinkedInReconnect();
		ReadHtml(message).ShouldNotContain("Reconnect LinkedIn");
		message.Body.ShouldNotContain("Reconnect LinkedIn");
	}

	[Fact]
	public void KeepsRequestsWithTheirHistoryEntries_GivenMultiplePosts()
	{
		var details = new FailureEmailDetails("Failed")
		{
			Batches =
			[
				new("rss", 1, "first", "publication-a", [new("mastodon", "RATE_LIMITED", FailureAction.Retry)]),
				new("rss", 2, "second", "publication-b", [new("linkedin", "AUTH_FAILED", FailureAction.Retry)])
			]
		};

		using var message = FailureEmailFormatter.CreateMessage("job:daily", details, null);
		var parts = WebUtility.HtmlDecode(ReadHtml(message)).Split("publication-b");

		parts.Length.ShouldBe(2);
		parts[0].ShouldContain("publication-a");
		parts[0].ShouldContain("/api/social-posts/history/first/retry");
		parts[0].ShouldContain("""{"platforms":["mastodon"]}""");
		parts[0].ShouldNotContain("linkedin");
		parts[1].ShouldContain("/api/social-posts/history/second/retry");
		parts[1].ShouldContain("""{"platforms":["linkedin"]}""");
		parts[1].ShouldNotContain("mastodon");
	}

	[Theory]
	[InlineData("job:")]
	[InlineData("")]
	public void EncodesUntrustedTextAndPreservesLineBreaks_GivenGeneralFailure(string prefix)
	{
		var details = new FailureEmailDetails("Error <img src=x>\r\nA & B\nRésumé");
		var context = new Dictionary<string, string> { ["<key>"] = "<script>alert(1)</script>" };

		using var message = FailureEmailFormatter.CreateMessage($"{prefix}<title>", details, context);
		var html = ReadHtml(message);

		html.ShouldContain("&lt;title&gt;");
		html.ShouldContain("Error &lt;img src=x&gt;<br>A &amp; B<br>");
		WebUtility.HtmlDecode(html).ShouldContain("Résumé");
		html.ShouldContain("&lt;key&gt;");
		html.ShouldContain("&lt;script&gt;");
		html.ShouldNotContain("<script>");
		html.ShouldNotContain("<img");
		html.ShouldNotContain("/retry");
		message.Body.ShouldContain(details.Message);
	}

	private static string ReadHtml(MailMessage message)
	{
		var view = message.AlternateViews.Single();
		view.ContentType.MediaType.ShouldBe("text/html");
		view.ContentType.CharSet.ShouldBe("utf-8");
		using var reader = new StreamReader(view.ContentStream);
		return reader.ReadToEnd();
	}
}
