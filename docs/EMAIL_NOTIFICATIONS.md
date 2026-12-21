# Email notifications for social posts

## Automated deliveries

With [email enabled](../README.md#email-notifications), the scheduler sends
at most one failure email per named job in a rolling four-hour window.
This [limit](EMAIL_RATE_LIMITING.md) applies to tips,
APOD, satellite images, random RSS posts, feed promotions and reminders.
An operator who triggers a recurring job manually gets the same behavior.
The recipient is the configured notification address.

The summary arrives after the last applicable retry. A partial delivery
can produce a `Succeeded` job status and still trigger an alert. A recovered
platform is omitted. If the whole job fails before any delivery, the usual
job failure message shares the same four-hour window.

## Reading an alert

### Renew LinkedIn access

For a LinkedIn `AUTH_FAILED` alert on a personal account, choose
**Reconnect LinkedIn** in the email or use the plain-text link. Select
**Reconnect LinkedIn** on the page and approve access with the configured
posting account. [Renewal](../README.md#reconnect-linkedin) requires no
API key and does not retry the post. Return to the email to review any
eligible retry. The reconnect link works independently of posting history
and contains no retry credential. It uses the same HTTPS origin as
retry links. Test emails omit it.

### Retry in the browser

Select **Review retry** for a single platform. The button opens a review
page. Check the platform, history ID, post text and images. Thread parts
appear in order, with each image and its alt text under the corresponding
part. The preview uses saved content, including the selected platform's
prepared text when available. Preview images may be smaller than the
originals. The retry still uses the saved originals.

The page only offers confirmation after the full preview loads. If an
image is unavailable or the delivery is no longer eligible, check the
latest history and the account before taking action. Opening a preview
does not reserve a retry. Confirmation checks eligibility again.

If delivery was uncertain, verify that neither the post nor any thread
segment exists before checking the box. Close the
page to cancel. Save the new history ID if a delivery fails again.

Each retry link is private. Anyone with it can view and retry that delivery
for up to 24 hours. Do not forward the email. The existing history claim
prevents a second send from the same entry for that platform. If the link
expires, check posting history and use the manual instructions below.

The button opens `GET /api/notifications/retry`. Its protected credential
is in the URL fragment. The page removes it from the address bar and
sends it in a JSON body to `POST /api/notifications/retry` for review.
The review response includes ordered segments with text and inline JPEG
previews. The page does not fetch external image URLs or expose storage
paths. The response instructs the browser to avoid caching the preview.
Only an explicit retry action can publish. No API key is embedded.
Use JavaScript and the original link. If an email client removes the
fragment, use the manual instructions.

Set the [email retry origin](../README.md#email-notifications) to the
HTTPS origin of the API that sent the alert. Keep the ASP.NET Core Data
Protection keys available across instances and restarts. An unavailable
key invalidates the link. An invalid origin leaves the manual path only.

### Manual retry

Each email includes HTML and plain text. In the HTML view, start with the
history lookup for the affected post, then read the heading above each
platform and error code.

- **Retry after fixing the issue** — Send the JSON shown under the POST
  path after correcting the cause of the failure.
- **Verify before retrying** — Check each listed account for the post
  before sending a request with `confirmNotPublished`.
- **Do not retry** or **Manual review required** — Inspect the provider
  and logs. These sections omit the retry request.

Find the job name, run ID and attempt count in the message. The publication
ID groups attempts for one post. Use the posting history ID next to each
failed platform for its retry. An RSS run can contain several posts and
a single post can have several history IDs.

For example, Bluesky might succeed immediately and Mastodon might still
be rate limited after two retries. The alert includes this information
for the final attempt. The following excerpt uses example IDs.

```text
tip-of-day (attempt 3)
Publication ID: <publication-id>
Posting history ID: <history-id>
GET /api/social-posts/history/<history-id>
- mastodon (RATE_LIMITED)
Fix the reported issue, then retry these platforms using the original content.
POST /api/social-posts/history/<history-id>/retry
{"platforms":["mastodon"]}
```

1. Check the latest history on the API that sent the notification. Supply
   the `X-Api-Key` header from your own secure configuration.
2. Resolve the reported issue. For an uncertain outcome, verify that the
   post is absent on each provider before using `confirmNotPublished`.
3. Send the listed JSON to the indicated POST route with the same API key
   and the `application/json` content type. Keep the returned `post.id` for
   any follow-up. A conflict means you should reload history first.

See [manual retries](../README.md#manual-retries-from-history) for a curl
example. Avoid rerunning the job. Successful platforms could get a duplicate
and the handler may select different content. If a provider accepted part
of a thread, complete it manually. A missing history record or snapshot
also prevents replay. Verify the remote post and check the logs.

## Configuration

Use the [email settings table](../README.md#email-notifications) for SMTP
configuration and recipient settings. Keep credentials out of source control.

## Gmail Configuration

If using Gmail, you'll need to:

1. Enable 2-factor authentication on your Google account
2. Generate an "App Password" at https://myaccount.google.com/apppasswords
3. Use the app password in the `Password` field

Example Gmail configuration:
```json
{
  "Email": {
    "Enabled": true,
    "SmtpHost": "smtp.gmail.com",
    "SmtpPort": 587,
    "UseSsl": true,
    "Username": "yourname@gmail.com",
    "Password": "abcd efgh ijkl mnop",
    "FromAddress": "yourname@gmail.com",
    "FromName": "BarretApi Notifications",
    "ToAddress": "admin@yourdomain.com"
  }
}
```

## Disabling Notifications

To disable email notifications, set `Enabled` to `false` or remove the Email configuration section entirely. The services will continue to function normally without sending emails.

## Testing

Send an empty `POST /api/notifications/test-failure` with the `X-Api-Key`
header to send a simulated failure alert to the configured recipient.
Use **Preview retry** to inspect sample text, an image and its alt text.
The simulation never reads real posting history or calls the publishing
service.
This uses the configured SMTP server without contacting social platforms
or creating posting history. See the
[request example](../README.md#test-failure-notification-email)
for response codes and retry guidance.

## Troubleshooting

### Emails Not Being Sent

1. Check that `Email:Enabled` is set to `true`
2. Verify SMTP credentials are correct
3. Check application logs for email sending errors
4. Ensure firewall allows outbound connections on the SMTP port
5. Verify your email provider allows SMTP access

### Authentication Failures

- Gmail: Use an app password, not your regular password
- Office 365: May require OAuth2 authentication (not currently supported)
- Self-hosted: Verify SMTP server settings and authentication requirements

### Logs

Email sending errors are logged at the Error level. Successful sends are logged at the Information level. Check your application logs for details:

```
[INF] Failure notification email sent successfully for NASA APOD to admin@example.com
[ERR] Failed to send email notification for NASA APOD failure
```

## Architecture

The email notification system is implemented as:

- **Interface**: `IEmailNotificationService` in `BarretApi.Core.Interfaces`
- **Configuration**: `EmailOptions` in `BarretApi.Core.Configuration`
- **Implementation**: `SmtpEmailNotificationService` in `BarretApi.Infrastructure.Services`

`JobDispatcher` sends the summary after the run. Posting services defer their
RSS and satellite alerts to the dispatcher for recurring jobs. A mail error
is logged and never restarts a publication.
