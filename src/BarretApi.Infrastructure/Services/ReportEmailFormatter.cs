using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using static System.Net.WebUtility;

namespace BarretApi.Infrastructure.Services;

internal static class ReportEmailFormatter
{
	public static MailMessage CreateMessage(EmailReport report, IEmailRetryLinkFactory links)
	{
		var text = new StringBuilder();
		var html = new StringBuilder("<div style='max-width:640px;margin:auto;font:16px/1.5 Arial;color:#152a40'>");
		html.Append($"<h1 style='font-size:22px'>{HtmlEncode(report.Subject)}</h1>");
		foreach (var section in report.Sections)
		{
			text.AppendLine(section.Heading);
			html.Append($"<h2 style='font-size:17px;color:#096660'>{HtmlEncode(section.Heading)}</h2>");
			foreach (var line in section.Lines)
			{
				text.AppendLine(line);
				html.Append($"<div style='padding:5px 0;overflow-wrap:anywhere'>{HtmlEncode(line)}</div>");
			}
			text.AppendLine();
		}

		if (report.ReconnectLinkedIn && links.CreateLinkedInReconnect() is { } link)
		{
			text.AppendLine($"Reconnect LinkedIn — {link}");
			html.Append($"<p><a style='display:inline-block;background:#075caa;color:white;padding:12px 20px;border-radius:5px' href='{HtmlEncode(link)}'>Reconnect LinkedIn</a></p>");
		}

		var message = new MailMessage
		{
			Subject = report.Subject,
			SubjectEncoding = Encoding.UTF8,
			Body = text.ToString(),
			BodyEncoding = Encoding.UTF8
		};
		message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(
			html.Append("</div>").ToString(), Encoding.UTF8, MediaTypeNames.Text.Html));
		return message;
	}
}
