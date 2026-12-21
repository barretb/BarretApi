using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using static System.Net.WebUtility;

namespace BarretApi.Infrastructure.Services;

internal sealed class FailureEmailFormatter(IEmailRetryLinkFactory? links, bool simulation)
{
	private readonly IEmailRetryLinkFactory? _links = links;
	private readonly bool _simulation = simulation;
	private bool _hasButtons;
	private const string CodeStyle = "font:13px/1.55 Consolas,monospace;word-break:break-all;overflow-wrap:anywhere;";
	private const string LabelStyle = "font-size:12px;font-weight:bold;letter-spacing:1px;text-transform:uppercase;";

	public static MailMessage CreateMessage(string postType, FailureEmailDetails details, IDictionary<string, string>? context,
		IEmailRetryLinkFactory? links = null)
	{
		var job = postType.StartsWith("job:", StringComparison.Ordinal);
		var name = job ? postType[4..] : postType;
		var timestamp = $"{DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC";
		var reconnect = details.TestNotice is null && details.Batches
			.Any(b => b.Failures.Any(f => f is { Platform: "linkedin", Code: "AUTH_FAILED" }))
			? links?.CreateLinkedInReconnect() : null;
		var message = new MailMessage
		{
			Subject = job ? $"BarretApi job alert — {name}" : $"BarretApi: {name} Post Failure",
			SubjectEncoding = Encoding.UTF8,
			Body = PlainText(details, context, timestamp, job ? null : name, reconnect),
			BodyEncoding = Encoding.UTF8
		};
		// MailMessage emits the text body first, then the preferred HTML alternative.
		var formatter = new FailureEmailFormatter(links, details.TestNotice is not null);
		var html = formatter.Html(name, details, context, timestamp, reconnect);
		message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(html, Encoding.UTF8, MediaTypeNames.Text.Html));
		return message;
	}

	private static string PlainText(FailureEmailDetails details, IDictionary<string, string>? context, string timestamp,
		string? postType, string? reconnect)
	{
		var body = new StringBuilder();
		if (postType is not null)
		{
			body.AppendLine($"A {postType} post has failed.").AppendLine().AppendLine("Error details");
		}
		body.AppendLine(details.ToPlainText()).AppendLine();
		if (reconnect is not null)
		{
			body.AppendLine($"Reconnect LinkedIn: {reconnect}").AppendLine("Reconnecting does not retry any posts.").AppendLine();
		}
		if (context is { Count: > 0 })
		{
			body.AppendLine("Additional context");
			foreach (var (key, value) in context)
			{
				body.AppendLine($"  {key}: {value}");
			}
			body.AppendLine();
		}
		return body.AppendLine($"Timestamp: {timestamp}").ToString();
	}

	private string Html(string name, FailureEmailDetails details, IDictionary<string, string>? context, string timestamp,
		string? reconnect)
	{
		var content = new StringBuilder();
		if (details.TestNotice is { } notice)
		{
			content.AppendLine($"<p style=\"margin:0 0 18px;padding:12px;background:#e0f2fe;color:#0c4a6e;border-left:4px solid #0284c7\"><strong>{HtmlEncode(notice)}</strong></p>");
		}
		content.AppendLine($"<div style=\"overflow-wrap:anywhere\">{HtmlEncode(details.Message).ReplaceLineEndings("<br>")}</div>");
		if (reconnect is not null)
		{
			content.AppendLine($"""
				<p>LinkedIn posting access needs attention. Reconnecting does not retry any posts.</p>
				<a href="{HtmlEncode(reconnect)}" rel="noreferrer" style="display:inline-block;margin-bottom:12px;background:#065f56;border-radius:6px;color:white;font-weight:bold;text-decoration:none;padding:11px 16px">Reconnect LinkedIn</a>
				""");
		}
		if (details.Batches.Count > 0)
		{
			AppendInstructions(content, details);
		}
		AppendContext(content, context);
		return $"""
			<!doctype html>
			<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"></head>
			<body style="margin:0;background:#eef3f7">
			<div style="max-width:760px;margin:0 auto;background:#ffffff;color:#203449;font:15px/1.5 Arial,sans-serif;overflow-wrap:anywhere">
				<div style="padding:22px 3%;background:#112b42;color:#ffffff;border-top:5px solid #2dd4bf">
					<div style="{LabelStyle}color:#99f6e4">BarretApi &nbsp; / &nbsp; Failure notification</div>
					<h1 style="font-size:24px;line-height:1.25;margin:8px 0 0;overflow-wrap:anywhere">{HtmlEncode(name)}</h1>
				</div>
				<div style="padding:20px 3%">{content}</div>
				<div style="padding:14px 3%;color:#475569;font-size:13px;border-top:1px solid #dbe4ec">BarretApi &nbsp; &middot; &nbsp; {timestamp}</div>
			</div>
			</body></html>
			""";
	}

	private void AppendInstructions(StringBuilder content, FailureEmailDetails details)
	{
		var noticePosition = content.Length;
		if (details.HasHistory)
		{
			content.AppendLine($"<p style=\"margin:6px 0 14px\">{FailureEmailDetails.CheckHistory}</p>");
			var jsonHeader = details.CanRetry ? FailureEmailDetails.JsonHeader : string.Empty;
			content.AppendLine($"<p style=\"font-size:14px;color:#40546a\"><strong>Manual API option</strong> &middot; {FailureEmailDetails.Headers} {jsonHeader}</p>");
		}
		foreach (var batch in details.Batches)
		{
			AppendBatch(content, batch);
		}
		if (_hasButtons)
		{
			content.Insert(noticePosition, _simulation
				? "<p>Try the preview buttons below. They cannot publish anything.</p>"
				: "<p><strong>Review the post and confirm in your browser.</strong> Each private link expires in 24 hours. Anyone with the link can view the post and its images and retry that delivery. Do not forward this email.</p>");
		}
		if (details.CanRetry)
		{
			content.AppendLine($"<p>{FailureEmailDetails.FollowUp}</p>");
		}
	}

	private void AppendBatch(StringBuilder content, FailureBatch batch)
	{
		content.AppendLine($"<h2 style=\"font-size:18px;border-top:1px solid #ccd8e2;padding-top:16px;margin:20px 0 6px\">{HtmlEncode(batch.Source)} &middot; Attempt {batch.Attempt}</h2>");
		if (batch.PublicationId is not null)
		{
			content.AppendLine($"<div>Publication ID &nbsp; <code style=\"display:inline-block;max-width:100%;{CodeStyle}\">{HtmlEncode(batch.PublicationId)}</code></div>");
		}
		if (batch.HistoryPath is { } path)
		{
			content.AppendLine($"<div>Posting history ID &nbsp; <code style=\"display:inline-block;max-width:100%;{CodeStyle}\">{HtmlEncode(batch.HistoryId)}</code></div>");
			content.AppendLine(Request("GET", path));
		}
		else
		{
			content.AppendLine($"<p><strong>{FailureEmailDetails.MissingHistory}</strong></p>");
		}
		foreach (var group in batch.Groups)
		{
			AppendGroup(content, group, batch);
		}
	}

	private void AppendGroup(StringBuilder content, FailureGroup group, FailureBatch batch)
	{
		var (title, color, background) = group.Action switch
		{
			FailureAction.Retry => ("Retry after fixing the issue", "#065f56", "#ecfdf5"),
			FailureAction.Verify => ("Verify before retrying", "#854d0e", "#fffbeb"),
			FailureAction.PublishedEvidence => ("Do not retry", "#991b1b", "#fff1f2"),
			_ => ("Manual review required", "#991b1b", "#fff1f2")
		};
		content.AppendLine($"<div style=\"margin:14px 0;padding:14px 2.5%;border-left:4px solid {color};background:{background}\">");
		content.AppendLine($"<h3 style=\"{LabelStyle}color:{color};margin:0 0 6px\">{title}</h3>");
		foreach (var failure in group.Failures)
		{
			content.AppendLine($"<div><strong>{HtmlEncode(DisplayName(failure.Platform))}</strong> &nbsp; <code style=\"{CodeStyle}\">{HtmlEncode(failure.Code)}</code></div>");
		}
		content.AppendLine($"<div style=\"margin-top:6px\">{HtmlEncode(group.Guidance)}</div>");
		if (batch.HistoryId is { } id && group.RetryBody() is { } json)
		{
			AppendButtons(content, group, id, color);
			content.AppendLine(Request("POST", $"{batch.HistoryPath}/retry", json));
		}
		content.AppendLine("</div>");
	}

	private void AppendButtons(StringBuilder content, FailureGroup group, string historyId, string color)
	{
		foreach (var failure in group.Failures)
		{
			var url = _links?.Create(historyId, failure, _simulation);
			if (url is null)
			{
				continue;
			}
			_hasButtons = true;
			var label = _simulation ? "Preview retry" : "Review retry";
			content.AppendLine($"""
				<a href="{HtmlEncode(url)}" rel="noreferrer" style="display:inline-block;margin:12px 8px 2px 0;background:{color};border-radius:6px;color:white;font-weight:bold;text-decoration:none;padding:11px 16px">{label} for {HtmlEncode(DisplayName(failure.Platform))}</a>
				""");
		}
	}

	private static string Request(string method, string path, string? json = null)
	{
		var payload = json is null ? string.Empty
			: $"<div style=\"border-top:1px solid #dbe4ec;margin-top:8px;padding-top:8px\">{HtmlEncode(json)}</div>";
		return $"""
			<div style="{CodeStyle}margin-top:10px;background:#fff;border:1px solid #c8d5df;padding:10px;color:#112b42">
				<strong>{method}</strong> {HtmlEncode(path)}{payload}
			</div>
			""";
	}

	private static string DisplayName(string platform)
	{
		return platform switch
		{
			"linkedin" => "LinkedIn",
			"mastodon" => "Mastodon",
			"bluesky" => "Bluesky",
			_ => platform
		};
	}

	private static string ContextLabel(string key)
	{
		return key switch
		{
			"JobName" => "Job name",
			"JobType" => "Job type",
			"RunId" => "Run ID",
			"ConsecutiveFailures" => "Consecutive failures",
			"NextRunUtc" => "Next run (UTC)",
			_ => key
		};
	}

	private static void AppendContext(StringBuilder content, IDictionary<string, string>? context)
	{
		if (context is not { Count: > 0 })
		{
			return;
		}
		content.AppendLine("""
			<h2 style="font-size:18px;margin:22px 0 8px">Run details</h2>
			<table style="width:100%;table-layout:fixed;border-collapse:collapse;font-size:14px;text-align:left;overflow-wrap:anywhere">
			""");
		foreach (var (key, value) in context)
		{
			content.AppendLine($"""
				<tr style="border-top:1px solid #dbe4ec">
					<th scope="row" style="width:36%;padding:6px 8px 6px 0;color:#40546a;vertical-align:top">{HtmlEncode(ContextLabel(key))}</th>
					<td style="padding:6px 0;word-break:break-word">{HtmlEncode(value)}</td>
				</tr>
				""");
		}
		content.AppendLine("</table>");
	}
}
