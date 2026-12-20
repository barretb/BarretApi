# Failure email limits

## One alert per job every four hours

The first failure that remains after retries can send an email immediately.
Once SMTP accepts it, the same job can send again four hours later, on the
next qualifying failure. The window uses elapsed UTC time. Skipped messages
are discarded. They do not extend the window or create a backlog.

For example, a YouTube job that runs every 15 minutes might repeatedly get
HTTP 503 responses. If it sends an alert at 01:15 UTC, the next 15 failed
runs are quiet. A failure at 05:15 UTC can send a new alert. A different
RSS job can still send its own alert at any time.

- The key is `job:{name}`, using the scheduler's stable job name. Scheduled
  and manual runs share it, even if the error message or platform changes.
- The limit covers feed errors, job configuration errors, partial deliveries
  and exhausted retries. Queue records processed inside a job share its key.
- Outside the scheduler, blog promotion, satellite and scheduled post
  processing each have an independent limit by service.
- Disabled email and rejected SMTP submissions do not consume a window.
  The [test endpoint](../README.md#test-failure-notification-email)
  bypasses the limit and leaves real alert windows untouched.

## Checking failures

Check `GET /api/jobs/{name}/runs` for every run and
`GET /api/social-posts/history` for delivery attempts and retry details.
Search application logs for `Suppressed a repeat failure alert` and the
job name. Throttling affects email only. Schedules, retries, job status and
posting history continue as usual.

## Persistence

The API uses the existing scheduled post storage account. No new settings
are required. Azure Table Storage keeps a row in `EmailRateLimit` under
`PostTypeNotifications` for each key. `LastEmailSentUtc` records the last
SMTP acceptance and `NextAllowedUtc` records when another alert can send.

An insert or conditional update reserves the key before contacting SMTP.
This prevents concurrent workers from sending duplicate messages. A rejected
send releases the reservation. A restart preserves stored windows. If a
worker stops during delivery, the reservation expires after four hours.

If storage cannot confirm the reservation, the API logs the error and skips
the send. If the final write fails, the provisional reservation stays in
place until expiry. The in-memory implementation used in tests keeps state
only for the lifetime of the process.
