using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Infrastructure.Services;
using NSubstitute;
using Shouldly;

namespace BarretApi.Infrastructure.UnitTests.Services;

public sealed class ReportEmailFormatter_CreateMessage_Tests
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task EncodesContentAndIncludesLinkOnlyForReminders_GivenReport(bool reconnect)
	{
		const string Link = "https://example.org/api/linkedin/reconnect";
		var links = Substitute.For<IEmailRetryLinkFactory>();
		links.CreateLinkedInReconnect().Returns(Link);
		var report = new EmailReport("Daily report", [new ReportSection("A & B", ["<img>"])], reconnect);

		using var mail = ReportEmailFormatter.CreateMessage(report, links);
		using var reader = new StreamReader(mail.AlternateViews.Single().ContentStream);
		var html = await reader.ReadToEndAsync();

		mail.Body.ShouldContain("<img>");
		html.ShouldContain("A &amp; B");
		html.ShouldContain("&lt;img&gt;");
		html.ShouldNotContain("<img>");
		html.Contains(Link).ShouldBe(reconnect);
		mail.Body.Contains(Link).ShouldBe(reconnect);
	}
}
