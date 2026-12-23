# BarretApi

BarretApi uses .NET 11, Aspire 17, and FastEndpoints. Publish to **Bluesky**,
**Mastodon**, and **LinkedIn** in a single request, with automatic threading
for long posts and automated blog promotion from an RSS feed.

## Table of Contents

- [Project Structure](#project-structure)
- [Getting Started](#getting-started)
- [Authentication](#authentication)
- [API Endpoints](#api-endpoints)
  - [POST /api/social-posts — Create Social Post (JSON)](#post-apisocial-posts--create-social-post-json)
  - [POST /api/social-posts/upload — Create Social Post (Multipart Upload)](#post-apisocial-postsupload--create-social-post-multipart-upload)
  - [Centralized posting history](#centralized-posting-history)
  - [Manual retries from history](#manual-retries-from-history)
  - [Automated post retries](#automated-post-retries)
  - [Test failure notification email](#test-failure-notification-email)
  - [Scheduled Post Management](#scheduled-post-management)
  - [POST /api/social-posts/scheduled/process — Process Due Scheduled Posts](#post-apisocial-postsscheduledprocess--process-due-scheduled-posts)
  - [GitHub release announcements](#github-release-announcements)
  - [Publishing tools](#publishing-tools)
  - [POST /api/social-posts/rss-promotion — Trigger RSS Blog Promotion](#post-apisocial-postsrss-promotion--trigger-rss-blog-promotion)
  - [On This Day](#on-this-day)
  - [POST /api/social-posts/rss-random — Post Random RSS Entry](#post-apisocial-postsrss-random--post-random-rss-entry)
  - [POST /api/social-posts/tips — Add Tip of the Day](#post-apisocial-poststips--add-tip-of-the-day)
  - [POST /api/social-posts/tips/post — Post Tip of the Day](#post-apisocial-poststipspost--post-tip-of-the-day)
  - [POST /api/social-posts/nasa-apod — Post NASA APOD to Social Platforms](#post-apisocial-postsnasa-apod--post-nasa-apod-to-social-platforms)
  - [POST /api/social-posts/satellite — Post Satellite Image](#post-apisocial-postssatellite--post-satellite-image)
  - [Job Scheduler](#job-scheduler)
    - [GET /api/jobs — List Scheduled Jobs](docs/JOB_SCHEDULER.md#get-apijobs--list-scheduled-jobs)
    - [GET /api/jobs/{name} — Get a Scheduled Job](docs/JOB_SCHEDULER.md#get-apijobsname--get-a-scheduled-job)
    - [POST /api/jobs — Create a Scheduled Job](docs/JOB_SCHEDULER.md#post-apijobs--create-a-scheduled-job)
    - [PUT /api/jobs/{name} — Update a Scheduled Job](docs/JOB_SCHEDULER.md#put-apijobsname--update-a-scheduled-job)
    - [DELETE /api/jobs/{name} — Delete a Scheduled Job](docs/JOB_SCHEDULER.md#delete-apijobsname--delete-a-scheduled-job)
    - [POST /api/jobs/{name}/run — Run a Job Immediately](docs/JOB_SCHEDULER.md#post-apijobsnamerun--run-a-job-immediately)
    - [GET /api/jobs/{name}/runs — List a Job's Run History](docs/JOB_SCHEDULER.md#get-apijobsnameruns--list-a-jobs-run-history)
    - [GET /api/jobs/types — List Registered Job Types](docs/JOB_SCHEDULER.md#get-apijobstypes--list-registered-job-types)
  - [Reconnect LinkedIn](#reconnect-linkedin)
  - [GET /api/linkedin/auth — Initiate LinkedIn OAuth Flow](#get-apilinkedinauth--initiate-linkedin-oauth-flow)
  - [GET /api/linkedin/auth/callback — LinkedIn OAuth Callback](#get-apilinkedinauthcallback--linkedin-oauth-callback)
  - [GET /api/linkedin/profile — Get LinkedIn Profile](#get-apilinkedinprofile--get-linkedin-profile)
  - [POST /api/word-cloud — Generate Word Cloud](#post-apiword-cloud--generate-word-cloud)
  - [POST /api/signboard — Generate Signboard Image](#post-apisignboard--generate-signboard-image)
  - [GET /api/avatars/random — Generate Random Avatar](#get-apiavatarsrandom--generate-random-avatar)
  - [GET /api/github/auth — Initiate GitHub OAuth Flow](#get-apigithubauth--initiate-github-oauth-flow)
  - [GET /api/github/auth/callback — GitHub OAuth Callback](#get-apigithubauthcallback--github-oauth-callback)
  - [GET /api/github/profile — Get GitHub Profile](#get-apigithubprofile--get-github-profile)
  - [POST /api/github/repos/sync — Sync GitHub Repositories](#post-apigithubrepos-sync--sync-github-repositories)
  - [GET /api/github/repos — List GitHub Repositories](#get-apigithubrepos--list-github-repositories)
  - [GET /api/github/repos/{name} — Get Repository Details](#get-apigithubreposname--get-repository-details)
  - [POST /api/github/repos/{name}/issues — Create GitHub Issue](#post-apigithubreposnameissues--create-github-issue)
- [Configuration](#configuration)
- [Deployment](#deployment)
- [Production Notes](#production-notes)

## Project Structure

```
src/
├── BarretApi.Api              # FastEndpoints API host
├── BarretApi.AppHost           # Aspire orchestration & configuration
├── BarretApi.Core              # Domain models, interfaces, services
├── BarretApi.Infrastructure    # Platform clients (Bluesky, Mastodon, LinkedIn)
└── BarretApi.ServiceDefaults   # Shared Aspire service defaults

tests/
├── BarretApi.Api.UnitTests
├── BarretApi.Core.UnitTests
└── BarretApi.Integration.Tests
```

## Getting Started

### Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
- [Aspire 17 CLI](https://aspire.dev/get-started/install-cli/) for local runs
- [Docker Desktop](https://www.docker.com/products/docker-desktop/) (for Azurite table storage in development)

### Run

```bash
# Start with Aspire AppHost (recommended — provisions Azurite automatically)
aspire start --apphost src/BarretApi.AppHost/BarretApi.AppHost.csproj

# Or run the API project directly (requires manual configuration)
dotnet run --project src/BarretApi.Api/BarretApi.Api.csproj
```

### Build & Test

```bash
dotnet build BarretApi.slnx -c Release
dotnet test --solution BarretApi.slnx -c Release --no-build
```

Swagger UI is available in development at the root URL when running the API.

### Dependency updates

[Dependabot](.github/dependabot.yml) checks NuGet packages and GitHub Actions
on Mondays at 8 AM Eastern. It groups minor and patch updates into one pull
request per ecosystem and proposes major updates separately. Review and
test the changes before merging. The configuration does not enable
automatic merging.

## Authentication

Authenticated API requests use the `X-Api-Key` header. The key is
configured in the Aspire AppHost as the `Auth:ApiKey` parameter.

Starting OAuth setup (`/api/linkedin/auth` or `/api/github/auth`) requires
`X-Api-Key`. [Reconnecting a personal LinkedIn account](#reconnect-linkedin)
uses LinkedIn sign-in instead. Callback and profile endpoints remain
anonymous. All other GitHub endpoints require the API key.

OAuth setup must start and finish in the same HTTPS browser session. Each authorization request sets a Secure, HttpOnly, SameSite=Lax cookie and a provider-specific, single-use state that expires after ten minutes. Missing, mismatched, expired, or replayed state is rejected with HTTP 400 before any token exchange. A new setup attempt for the same provider in the same browser replaces the previous cookie.

Pending OAuth state is held in memory: restarting the API requires restarting authorization. With multiple replicas, route setup and callback to the same instance using session affinity; a callback on another replica fails closed.

## API Endpoints

---

### POST /api/social-posts — Create Social Post (JSON)

Creates a cross-platform social post. Images are supplied as URL references and downloaded server-side before publishing.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |
| **Content-Type** | `application/json` |

#### Request Body

| Field | Type | Required | Description |
|---|---|---|---|
| `text` | `string` | If no image or card text | Up to 10,000 characters. |
| `hashtags` | `string[]` | No | Hashtags to append (no spaces, max 100 chars each). |
| `platforms` | `string[]` | No | Target platforms: `bluesky`, `mastodon`, `linkedin`. |
| `scheduledFor` | `string` (ISO 8601) | No | Future UTC datetime for deferred posting. When set, request is queued and not published immediately. |
| `autoThread` | `boolean` | No | When `true`, text exceeding the platform character limit is automatically split into a reply-chain thread. Defaults to `false`. |
| `dryRun` | `boolean` | No | Preview text and images. Default `false`. |
| `card` | `object` | No | Generate a social or quote card. |
| `images` | `object[]` | No | Up to 4 image references. |
| `images[].url` | `string` | Yes | Absolute URL of the image. |
| `images[].altText` | `string` | Yes | Alt text for the image (max 1,500 chars). |

#### Example — Post to All Platforms

```http
POST /api/social-posts
```

```json
{
  "text": "Hello from BarretApi! #dotnet #aspire",
  "hashtags": ["webapi"],
  "platforms": ["linkedin", "bluesky", "mastodon"],
  "images": [
    {
      "url": "https://example.com/photo.jpg",
      "altText": "A descriptive alt text for the image"
    }
  ]
}
```

#### Example — Post to a Single Platform

```http
POST /api/social-posts
```

```json
{
  "text": "Just shipped a new feature!",
  "platforms": ["bluesky"]
}
```

#### Example — Text-Only Post with Hashtags

```http
POST /api/social-posts
```

```json
{
  "text": "Exploring the new .NET 10 features today",
  "hashtags": ["dotnet", "csharp", "aspire"],
  "platforms": ["bluesky", "mastodon"]
}
```

#### Example — Auto-Thread a Long Post

```http
POST /api/social-posts
```

```json
{
  "text": "This is a very long post that exceeds the platform character limit. When autoThread is enabled, the text is automatically split into multiple segments and posted as a reply chain. Each segment breaks at paragraph or word boundaries for readability.",
  "platforms": ["bluesky", "mastodon"],
  "autoThread": true
}
```

#### Text Shortening

Without `autoThread`, text over a platform's limit (Bluesky 300, Mastodon instance limit, LinkedIn 3,000) is shortened for that platform only. Trailing hashtags are dropped first, then the text before the first URL is truncated at a word boundary with `…`. URLs are never cut.

#### Preview Without Publishing

Set `dryRun` to `true` on the JSON or multipart endpoint. A preview takes
precedence over `scheduledFor`. It downloads remote images once, checks
platform limits and prepares the same text, thread segments and image bytes
used for posting. It skips uploads, publishing, scheduling and posting history.
Remote URLs still receive a request, with a 1 MiB download limit per image.

The response has `dryRun: true`, `postedAt: null` and `scheduled: false`.
Check each platform's `success`, `errorCode` and `error` even on HTTP 200.
Thread previews include `threadedPosts`. Each successful result includes an
`imagePreviews` array with these fields for each attachment.

- `altText`, `originalContentType` and `originalBytes` describe the input.
- `contentType`, `preparedBytes`, `width`, `height` and `convertedOrResized`
  describe the image prepared for that platform.
- `maxBytes` and `maxPixels` give platform limits. The pixel cap can be null.
- `thumbnailJpeg` is a base64 JPEG. Decode it or prepend
  `data:image/jpeg;base64,` to display it.

```json
{
  "text": "Your announcement text...",
  "card": { "kind": "social" },
  "platforms": ["bluesky", "mastodon"],
  "autoThread": true,
  "dryRun": true
}
```

#### Example — Schedule a Post for Later

```http
POST /api/social-posts
```

```json
{
  "text": "Launching the release announcement tomorrow morning.",
  "hashtags": ["release", "dotnet"],
  "platforms": ["linkedin", "bluesky"],
  "scheduledFor": "2026-03-23T14:30:00Z"
}
```

#### Response — 200 OK (Scheduled)

```json
{
  "results": [],
  "postedAt": null,
  "scheduled": true,
  "scheduledPostId": "sp_01HZYD3M5Q9K6Q",
  "scheduledFor": "2026-03-23T14:30:00+00:00"
}
```

#### Response — 200 OK (Threaded Post)

When `autoThread` is `true` and the text exceeds the platform limit, the response includes per-segment details:

```json
{
  "results": [
    {
      "platform": "bluesky",
      "success": true,
      "postId": "at://did:plc:abc123/app.bsky.feed.post/xyz789",
      "postUrl": "https://bsky.app/profile/handle/post/xyz789",
      "shortenedText": "First segment content",
      "threaded": true,
      "threadedPosts": [
        {
          "success": true,
          "postId": "at://did:plc:abc123/app.bsky.feed.post/xyz789",
          "postUrl": "https://bsky.app/profile/handle/post/xyz789",
          "publishedText": "First segment"
        },
        {
          "success": true,
          "postId": "at://did:plc:abc123/app.bsky.feed.post/abc456",
          "postUrl": "https://bsky.app/profile/handle/post/abc456",
          "publishedText": "Second segment"
        }
      ]
    }
  ],
  "postedAt": "2026-03-25T12:00:00+00:00"
}
```

#### Response — 200 OK (All Platforms Succeeded)

```json
{
  "results": [
    {
      "platform": "linkedin",
      "success": true,
      "postId": "urn:li:share:123456789",
      "postUrl": "https://www.linkedin.com/feed/update/urn%3Ali%3Ashare%3A123456789",
      "shortenedText": "Hello from BarretApi! #dotnet #aspire #webapi"
    },
    {
      "platform": "bluesky",
      "success": true,
      "postId": "at://did:plc:abc123/app.bsky.feed.post/xyz789",
      "postUrl": "https://bsky.app/profile/your-handle.bsky.social/post/xyz789",
      "shortenedText": "Hello from BarretApi! #dotnet #aspire #webapi"
    },
    {
      "platform": "mastodon",
      "success": true,
      "postId": "109876543210",
      "postUrl": "https://mastodon.social/@you/109876543210",
      "shortenedText": "Hello from BarretApi! #dotnet #aspire #webapi"
    }
  ],
  "postedAt": "2026-03-01T12:00:00+00:00"
}
```

#### Response — 207 Multi-Status (Partial Success)

Returned when at least one platform succeeded and at least one failed.

```json
{
  "results": [
    {
      "platform": "linkedin",
      "success": false,
      "error": "LinkedIn API rejected the content",
      "errorCode": "VALIDATION_FAILED"
    },
    {
      "platform": "bluesky",
      "success": true,
      "postId": "at://did:plc:abc123/app.bsky.feed.post/xyz789",
      "postUrl": "https://bsky.app/profile/your-handle.bsky.social/post/xyz789",
      "shortenedText": "Hello from BarretApi! #dotnet #aspire #webapi"
    }
  ],
  "postedAt": "2026-03-01T12:00:00+00:00"
}
```

#### Response — 502 Bad Gateway (All Platforms Failed)

```json
{
  "results": [
    {
      "platform": "linkedin",
      "success": false,
      "error": "Authentication failed",
      "errorCode": "AUTH_FAILED"
    },
    {
      "platform": "bluesky",
      "success": false,
      "error": "Rate limit exceeded",
      "errorCode": "RATE_LIMITED"
    }
  ],
  "postedAt": "2026-03-01T12:00:00+00:00"
}
```

#### Status Codes

| Code | Meaning |
|---|---|
| **200** | All targeted platforms succeeded. |
| **207** | Partial success — at least one platform succeeded and at least one failed. |
| **400** | Request validation failed. |
| **401** | Missing or invalid `X-Api-Key`. |
| **502** | All targeted platforms failed. |

#### Auto-Threading Behavior

When `autoThread` is `true`, text that exceeds a platform's character limit is split into multiple segments and posted as a reply chain. Text is split intelligently using grapheme cluster counting (correct for multi-byte Unicode) with the following break priority:

1. Paragraph boundaries (`\n\n`)
2. Line breaks (`\n`)
3. Word boundaries
4. Hard cut (last resort)

Images are attached only to the **first segment** of a thread. If any segment fails to post, subsequent segments are marked with error code `THREAD_BROKEN`.

| Platform | Thread Support | Character Limit | Chaining Mechanism |
|---|---|---|---|
| **Bluesky** | Yes | 300 grapheme clusters | Reply chain with root + parent references |
| **Mastodon** | Yes | Instance-dependent (typically 500) | Sequential replies via `in_reply_to_id` |
| **LinkedIn** | No native threading | 3,000 characters | Each segment posted independently |

---

### POST /api/social-posts/cards — Render a social or quote card

Send JSON with the usual `X-Api-Key` to receive a 1200 × 630 JPEG with
`Content-Type: image/jpeg`. This endpoint only renders an image.

```json
{
  "kind": "quote",
  "text": "Give each step a name that tells you what it does.",
  "attribution": "Power Automate Tip of the Day"
}
```

Use `social` (default) for a headline or `quote` for a quotation.
Supply up to 320 characters of text and an optional single-line attribution
of up to 72 characters. Invalid input returns HTTP 400.

To attach the image to an immediate or scheduled JSON post, put the same
object in `card` on `POST /api/social-posts`. Omit `card.text` to use the
caption, or omit the caption to use the generated alt text. A caption longer
than 320 characters needs a shorter `card.text`. Combining `images` and
`card` returns HTTP 400. Preview a quote with a separate caption like this.

```json
{
  "text": "A small improvement for your next flow",
  "card": {
    "kind": "quote",
    "text": "Give each step a name that tells you what it does.",
    "attribution": "Power Automate Tip of the Day"
  },
  "dryRun": true
}
```

---

### POST /api/social-posts/upload — Create Social Post (Multipart Upload)

Creates a cross-platform social post with images uploaded as files via `multipart/form-data`. Alt texts are paired with images in order.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |
| **Content-Type** | `multipart/form-data` |

#### Form Fields

| Field | Type | Required | Description |
|---|---|---|---|
| `text` | `string` | Yes (if no images) | Post body text (max 10,000 chars). |
| `hashtags` | `string[]` | No | Hashtags to append. |
| `platforms` | `string[]` | No | Target platforms: `bluesky`, `mastodon`, `linkedin`. |
| `scheduledFor` | `string` (ISO 8601) | No | Future UTC datetime for deferred posting. |
| `images` | `file[]` | No | Up to 4 image files (JPEG, PNG, GIF, WebP; max 1 MB each). |
| `dryRun` | `boolean` | No | Preview the files and text. |
| `autoThread` | `boolean` | No | Split long text into a thread. |
| `altTexts` | `string[]` | Yes (if images) | One alt text per image, matched by position (max 1,500 chars each). |

#### Example — Upload with Images

```http
POST /api/social-posts/upload
Content-Type: multipart/form-data
```

| Field | Value |
|---|---|
| `text` | `Check out this screenshot!` |
| `hashtags` | `dotnet`, `aspire` |
| `platforms` | `bluesky`, `mastodon` |
| `images` | `screenshot.png` |
| `altTexts` | `Screenshot of the new dashboard` |

#### Example — Multiple Images

```http
POST /api/social-posts/upload
Content-Type: multipart/form-data
```

| Field | Value |
|---|---|
| `text` | `Before and after comparison` |
| `platforms` | `bluesky`, `linkedin` |
| `images` | `before.jpg`, `after.jpg` |
| `altTexts` | `Before the refactor`, `After the refactor` |

#### Example — Schedule an Upload Post for Later

```http
POST /api/social-posts/upload
Content-Type: multipart/form-data
```

| Field | Value |
|---|---|
| `text` | `Scheduled image post for tomorrow` |
| `platforms` | `bluesky`, `mastodon` |
| `scheduledFor` | `2026-03-23T16:00:00Z` |
| `images` | `launch-banner.png` |
| `altTexts` | `Launch banner showing feature highlights` |

#### Response

Same response shape and status codes as [`POST /api/social-posts`](#post-apisocial-posts--create-social-post-json).

When `scheduledFor` is provided and is in the future, the response indicates the post was scheduled:

```json
{
  "results": [],
  "postedAt": null,
  "scheduled": true,
  "scheduledPostId": "sp_01HZYD3M5Q9K6Q",
  "scheduledFor": "2026-03-23T20:00:00+00:00"
}
```

#### Image Constraints

- **Max 4 images** per request.
- Allowed content types: `image/jpeg`, `image/png`, `image/gif`, `image/webp`.
- **Max 1 MB** per image.
- Alt text count **must** match image count.
- Alt texts must not be blank and must not exceed 1,500 characters.

---

### Centralized posting history

BarretApi records each publishing attempt from the API, one-off queue, and
recurring jobs. Use the following routes with the `X-Api-Key` header.

| Method | Route | Result |
| --- | --- | --- |
| GET | `/api/social-posts/history` | Attempts, newest first. |
| GET | `/api/social-posts/history/{id}` | One `post`, or 404 if unknown. |
| POST | `/api/social-posts/history/{id}/retry` | Retry failed platforms. |

For example, find recent partial deliveries that targeted Mastodon.

```bash
curl -G -H "X-Api-Key: $BARRET_API_KEY" \
  -d status=Partial -d platform=mastodon -d pageSize=10 \
  https://api.barretblake.com/api/social-posts/history
```

An example response follows. A platform filter selects whole attempts so the
results still show which other platforms succeeded.

```json
{
  "posts": [
    {
      "id": "2516035550000000000-123456789012345678901234567890ab",
      "attemptedAtUtc": "2026-12-19T14:00:01Z",
      "completedAtUtc": "2026-12-19T14:00:04Z",
      "kind": "Automated",
      "source": "tip-of-day",
      "job": {
        "name": "daily-tip",
        "runId": "run-example",
        "publicationId": "a026ba9158094738817add84ab8a04af",
        "trigger": "Scheduled",
        "attempt": 3
      },
      "text": "Use small batches.",
      "hashtags": [],
      "imageCount": 0,
      "status": "Partial",
      "retryablePlatforms": ["mastodon"],
      "results": [
        {
          "platform": "bluesky",
          "success": true,
          "postId": "example",
          "postUrl": "https://example.com/post/1",
          "publishedText": "Use small batches."
        },
        {
          "platform": "mastodon",
          "success": false,
          "errorCode": "RATE_LIMITED"
        }
      ]
    }
  ],
  "continuationToken": null
}
```

| Optional query parameter | Meaning |
| --- | --- |
| `kind` | `Immediate`, `Scheduled` (one-off queue), or `Automated` (job). |
| `source` | Content type listed below. |
| `status` | Overall outcome of `Succeeded`, `Partial`, or `Failed`. |
| `platform` | `bluesky`, `mastodon`, or `linkedin`. |
| `jobName`, `scheduledPostId` | Recurring job or one-off post identifier. |
| `from`, `to` | Inclusive ISO 8601 attempt start times in UTC. |
| `pageSize`, `continuationToken` | Default 25, range 1–100. |

Sources include `post`, `upload`, `thread`, `rss-promotion`, `rss-reminder`,
`rss-random`, `on-this-day`, `github-release`, `tip-of-day`, `nasa-apod`,
`satellite`, `github-roundup`, `earth-observatory` and `signboard`.
Repeat the same filters with each returned
`continuationToken` until it is null.

Thread results include individual `segments`. Scheduled retries have the same
`scheduledPostId` and a new `scheduledAttempt`. Each attempt lists only its own
delivery results. Queue management and retry decisions still use the original
scheduled post record. Previews, queue creation, and job runs that produce no
posts do not create history entries.

History starts at deployment. The API creates the `socialposthistory` Azure
table on first use in the existing scheduled post storage account, using its
partition key. Records persist independently of job run retention. History
stores post text and receipts but excludes image files, private blob names,
raw exceptions, and provider error messages. A failed history write is logged
and can leave a gap. It never triggers another publish.

### Manual retries from history

Find the failed attempt with `GET /api/social-posts/history`, then inspect
`GET /api/social-posts/history/{id}`. Use the **attempt ID** and choose one
or more distinct names from `post.retryablePlatforms`. The API checks live
queue and RSS records before sending. Automatic retries have priority.
An empty list means this attempt has no available retries.

```bash
curl -X POST -H "X-Api-Key: $BARRET_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{"platforms":["mastodon"]}' \
  "https://api.barretblake.com/api/social-posts/history/$ID/retry"
```

The request sends the original content once to each selected platform.
Content edits are rejected. For uncertain outcomes such as timeouts, first
verify that the post is absent on every selected provider. Only then add
`"confirmNotPublished": true` to the body. A successful receipt, post ID,
URL or published thread segment always blocks replay of that platform.

The response contains a new `post` with `retryOfId`, a new `id`, and results
for just the requested platforms. HTTP 200 means success, 207 means partial
delivery and 502 means all selected deliveries failed. If a retry fails,
use its new ID for another attempt. The original receipts remain available.
HTTP 400 indicates invalid input, 404 an unknown ID and 409 a conflict such
as a stale attempt, missing content or an already claimed platform.

For new failures the API keeps a private snapshot under `history/` in the
scheduled post blob container. This includes prepared text, thread segments,
available original image bytes and alt text. Snapshots persist with history.
The API never returns private blob paths or image data. Incomplete image
downloads cannot be replayed as text. Older records without retry metadata
support immediate plain text posts and random RSS text posts, plus scheduled
posts with verifiable queue content and any original uploads. Older automated
attempts lack enough information to exclude subsequent deliveries.

Claims are saved before publishing. A crash can leave a claim consumed
without a new receipt. Check the provider before taking further action.
Scheduled retries update the live queue, and successful RSS retries prevent
the next poll from sending the same entry again.

### Automated post retries

Recurring jobs, including manual runs of those jobs, automatically retry
individual platforms. In the example above, only Mastodon gets another
attempt. The job reuses the selected tip, article or NASA image, the text
prepared for each platform, and any downloaded image bytes. RSS entries
and reminders each have their own delivery results.

Use the existing [job settings](docs/JOB_SCHEDULER.md) to control retries.
With `maxRetryCount` set to 2 and `retryBaseDelaySeconds` set to 30, the job
waits 30 seconds before the first retry and 60 before the second. Set
`maxRetryCount` to 0 to disable retries. Immediate API requests and the
one-off scheduled queue keep their existing behavior.

- Rate limits, configuration lookup failures and image download or upload
  failures can be retried. Authentication and validation rejections stop.
- A success, post ID, URL or published thread segment prevents replay.
  Check the provider before resending after timeouts or other uncertain
  outcomes. Manually running the job starts a new publication.
- Retries run in memory. The scheduler reserves the occurrence before
  sending, so restarting can interrupt retries without replaying the slot.
  Automated RSS promotions also reserve each entry and reminder in storage.
  Later polls skip interrupted or uncertain deliveries and posts that
  reached at least one platform. Confirmed total failures remain eligible.

Use `GET /api/social-posts/history?kind=Automated&jobName=daily-tip` with
your job name. Group attempts by `job.runId` and `job.publicationId`, then
read the latest result for each platform in `job.attempt` order. A retry
lists only the platforms attempted in that round.

If any platform still fails, the run qualifies for a
[failure email](#email-notifications), including partial deliveries.
Use the history ID and request body next to each failure to
[retry that platform](#manual-retries-from-history).

### Test failure notification email

Send an empty `POST /api/notifications/test-failure` with your API key.
Each request sends one `[TEST]` alert to the recipient in the
[email settings](#email-notifications). The API uses the regular failure
email template with simulated Mastodon and LinkedIn failures. It never
runs a job, contacts social platforms, or writes posting history.
The history ID is fictional. Do not run the retry examples in the email.
The **Preview retry** buttons show a sample post with an image and
simulate confirmation without publishing or writing history.

```bash
curl -X POST -H "X-Api-Key: $BARRET_API_KEY" \
  https://api.barretblake.com/api/notifications/test-failure
```

HTTP 200 confirms SMTP acceptance. Inbox delivery can still fail.

```json
{
  "accepted": true,
  "message": "The SMTP server accepted the test email."
}
```

The API returns 400 for a body or query parameters, 401 for a missing or
invalid key, 502 if SMTP acceptance cannot be confirmed, and 503 when
email notifications are disabled.

### Scheduled Post Management

Manage the existing one-off scheduled-post queue and its published history. These endpoints require `X-Api-Key`; mutations accept JSON. They do not call social providers. Immediate posts created without `scheduledFor` are not stored in this history. Recurring job definitions remain under `/api/jobs`.

| Method | Route | Purpose |
|---|---|---|
| GET | `/api/social-posts/scheduled` | List scheduled records, including published, failed, and cancelled records. |
| GET | `/api/social-posts/scheduled/{id}` | Inspect content, delivery receipts, operator confirmations, and the current version. |
| PATCH | `/api/social-posts/scheduled/{id}` | Edit or reschedule a pending post that has never been attempted. |
| POST | `/api/social-posts/scheduled/{id}/cancel` | Cancel a pending post while preserving its history. |
| POST | `/api/social-posts/scheduled/{id}/reconcile` | Record externally verified, fully published deliveries. |
| POST | `/api/social-posts/scheduled/{id}/retry` | Queue an explicit retry of the remaining verified non-deliveries. |

#### List and Inspect

List query parameters:

| Parameter | Default | Description |
|---|---|---|
| `status` | All | Case-insensitive name: `Pending`, `Processing`, `Published`, `Failed`, `NeedsReview`, or `Cancelled`. |
| `from` | None | Inclusive lower bound on the scheduled timestamp, using an ISO 8601 date/time. Prefer an explicit UTC `Z`. |
| `to` | None | Inclusive upper bound on the scheduled timestamp; must not precede `from`. |
| `pageSize` | 50 | Maximum page size, from 1 to 100. |
| `continuationToken` | None | Opaque token from the previous response. URL-encode it and keep the same filters. |

```http
GET /api/social-posts/scheduled?status=NeedsReview&pageSize=50
X-Api-Key: YOUR_API_KEY
```

The response contains `posts` and `continuationToken`. Each summary includes `scheduledPostId`, `status`, `version`, `textPreview`, `scheduledForUtc`, `createdAtUtc`, `publishedAtUtc`, `platforms`, `attemptCount`, and `successfulPlatformCount`. Pagination follows Azure Table row-key order, not chronological order. Keep paging until the token is null, even if a page is empty. For a calendar, query the desired scheduled date range and sort the collected records by `scheduledForUtc`.

The details endpoint returns the summary under `post`, plus `text`, `hashtags`, `autoThread`, `images`, `deliveries`, `confirmations`, attempt/lease/update timestamps, error details, `lastManagementAction`, and `managementNote`. Image details identify URL versus uploaded sources, alt text, and available file metadata; they do not expose private blob names. Delivery details include platform post IDs, URLs, success/error information, and original thread-segment receipts. No raw exception objects are returned.

#### Versioned Changes

Every mutation requires `version`, copied exactly from the latest details response's `post.version` or list summary. Treat it as an opaque string; preserve embedded quotes when serializing JSON. Wildcard versions are rejected. A concurrent scheduler claim or another edit causes HTTP `409`; reload the record before deciding whether to repeat the action. The URL identifies the post; an `id` supplied in the body cannot change the target.

| Status | Meaning |
|---|---|
| 200 | Operation completed; the response contains updated details and the new version. |
| 400 | Invalid input, missing version/confirmation, or invalid merged content. |
| 401 | Missing or invalid API key. |
| 404 | Scheduled post not found. |
| 409 | Stale version, concurrent write, or operation not allowed in the current state. |

#### Edit, Reschedule, and Cancel

PATCH fields are optional, but at least one change is required. Omitted or null fields retain their current value.

| Field | Description |
|---|---|
| `version` | Required current version. |
| `text` | Up to 10,000 characters. Empty text is allowed only if an image remains. |
| `hashtags` | Replacement array; `[]` clears it. Up to 100 nonblank tags, each at most 100 characters without whitespace. |
| `platforms` | Replacement array of distinct configured platform names; at least one is required when supplied. |
| `images` | Replacement URL attachments, each with `url` and `altText`. `[]` removes URL attachments. |
| `removeUploadedImages` | When true, removes uploaded attachments from the post. It does not delete the underlying blobs. |
| `autoThread` | Replaces the threading setting. |
| `scheduledFor` | New future ISO 8601 timestamp, normalized to UTC. |

The combined number of retained uploads and URL attachments cannot exceed four. URL attachments use HTTP(S) URLs up to 2,048 characters and nonblank alt text up to 1,500 characters. New file uploads still use the existing create-upload endpoint; PATCH does not accept arbitrary storage blob references.

```http
PATCH /api/social-posts/scheduled/POST_ID
X-Api-Key: YOUR_API_KEY
Content-Type: application/json
```

```json
{
  "version": "<current post.version>",
  "text": "Updated launch announcement",
  "autoThread": true,
  "scheduledFor": "2026-09-20T14:00:00Z"
}
```

Only `Pending` posts with no attempts or delivery history can be edited. A pending retry can be cancelled, but its content cannot be rewritten after earlier deliveries. To cancel, POST to `/{id}/cancel` with `version` and a nonblank `note` of at most 1,000 characters. Cancellation retains the record and receipts, prevents future processing, and does not remove anything already published. Processing, published, and cancelled records cannot be cancelled.

#### Reconcile and Retry

For a `NeedsReview` or `Failed` record:

1. GET its details and inspect the provider accounts, including any partial threads.
2. POST confirmed complete deliveries to `/{id}/reconcile`. Each entry identifies an unresolved target platform and its published post ID; an HTTP(S) post URL is optional.
3. If unresolved platforms remain, the record stays `NeedsReview` and is not automatically replayed. Confirmations retain the operator's note and timestamp. Once all targets are confirmed successful, the record becomes `Published`.
4. After verifying that no post exists for every remaining platform, POST to `/{id}/retry` with the new version, exactly those remaining platform names, `confirmNotPublished: true`, and an explanatory note.

Example reconciliation body:

```json
{
  "version": "<current post.version>",
  "note": "Verified the complete Bluesky thread in the account",
  "publishedDeliveries": [
    {
      "platform": "bluesky",
      "postId": "at://did:plc:example/app.bsky.feed.post/example",
      "postUrl": "https://bsky.app/profile/example/post/example"
    }
  ]
}
```

Example retry body after reloading the updated version:

```json
{
  "version": "<new post.version>",
  "platforms": ["mastodon"],
  "confirmNotPublished": true,
  "note": "Checked Mastodon; neither a root post nor thread replies were published"
}
```

Retry queues the record as `Pending` for the next processor run, or for an optional future `scheduledFor`. It retains successful receipts, which the processor skips. The endpoint does not publish synchronously. Repeated requests with an old version return `409`.

A failed delivery with any published post ID, URL, or successful thread segment cannot be retried as a whole. Complete that thread manually and reconcile it as fully published. Original segment receipts remain available alongside the operator confirmation. Existing successful receipts cannot be overwritten.

`Processing` records must first be recovered by the scheduled-post processor after their claim expires; management endpoints never take over an active claim. For legacy records whose target list was omitted, reconciliation/retry resolves the current configured platform set and requires the caller to account for all of it. Operator notes and the latest management action are stored with the post; these fields are not a full immutable audit log. These controls cannot guarantee exactly-once delivery across provider APIs and local storage.

---

### POST /api/social-posts/scheduled/process — Process Due Scheduled Posts

Processes scheduled posts that are due (`scheduledFor <= now`), posts them to configured target platforms, and returns run metrics.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |
| **Content-Type** | `application/json` |

#### Delivery Recovery

Scheduled records retain `autoThread` and the target platforms selected when scheduled. Each platform result is saved before the next platform is attempted. Subsequent runs skip successful deliveries and retry confirmed failures, such as rate limits or image preparation failures. A failure in one record or its notification does not stop the remaining batch.

Processing uses optimistic concurrency and a 15-minute claim, renewed before each platform attempt. Each attempt has a five-minute cancellation timeout. The next processing run moves expired claims to `NeedsReview`, returning `DELIVERY_UNCERTAIN` in the run's failures. Partial threads and ambiguous provider failures also require review: a timeout or interrupted process may have occurred after a post was accepted. Automatic HTTP retries for publishing methods are disabled.

Use the [scheduled post management endpoints](#scheduled-post-management) to inspect receipts, confirm remotely published deliveries, and explicitly retry verified non-deliveries. Complete partially published threads manually and reconcile them instead of replaying the whole thread. There is no need to edit storage records directly.

Legacy pending records remain supported (`autoThread` defaults to `false` because it was not previously stored). Legacy failed records without delivery tracking require review before retrying; their earlier successful deliveries cannot be inferred safely. These safeguards do not promise exactly-once delivery across a remote provider and local storage.

#### Request Body

| Field | Type | Required | Description |
|---|---|---|---|
| `maxCount` | `int` | No | Optional cap for number of due posts to process in a single run (1-1000). |

#### Example

```http
POST /api/social-posts/scheduled/process
```

```json
{
  "maxCount": 100
}
```

#### Response — 200 OK (All Attempted or Partial Success)

```json
{
  "runId": "sched-run-20260322180000-a1b2c3",
  "startedAtUtc": "2026-03-22T18:00:00+00:00",
  "completedAtUtc": "2026-03-22T18:00:03+00:00",
  "dueCount": 3,
  "attemptedCount": 3,
  "succeededCount": 2,
  "failedCount": 1,
  "skippedCount": 0,
  "failures": [
    {
      "scheduledPostId": "sp_01HZYD3M5Q9K6Q",
      "scheduledForUtc": "2026-03-22T17:59:00+00:00",
      "platforms": ["bluesky", "mastodon"],
      "errorCode": "PLATFORM_ERROR",
      "errorMessage": "No platform succeeded for the scheduled post.",
      "attemptedAtUtc": "2026-03-22T18:00:02+00:00"
    }
  ]
}
```

#### Response — 502 Bad Gateway (All Attempts Failed)

Returned when at least one due post was attempted and no attempts succeeded.

#### Status Codes

| Code | Meaning |
|---|---|
| **200** | Processing completed with at least one success, or no due posts to process. |
| **400** | Request validation failed. |
| **401** | Missing or invalid `X-Api-Key`. |
| **502** | Due posts were attempted and all attempts failed. |

---

### Publishing tools

Use `X-Api-Key` for these requests. Existing feeds and schedules keep their
defaults when you omit the new fields.

#### Feed selection and reminders

Use `filter` on `rss-promotion`, `rss-random` and `on-this-day` in either the
social post request or the job arguments. For example, this promotion
selects matching articles and enables a reminder after two days.

```json
{
  "feedUrl": "https://example.org/feed.xml",
  "filter": {
    "includeKeywords": ["Aspire", "Azure"],
    "excludeAuthors": ["Guest"],
    "includeCategories": ["Development"]
  },
  "enableReminderPosts": true,
  "reminderDelayHours": 48
}
```

Each list accepts up to 50 strings of 1–160 characters. Matching ignores
case. Keywords match part of the title or summary. Authors and categories
(including tags) match entire values. Use `includeAuthors`, `excludeKeywords`
and `excludeCategories` for the other combinations. Any term in a list can
match. Every populated inclusion list must match and exclusions win.

Only `rss-promotion` supports reminder overrides. Omitted settings inherit
the service defaults. The delay accepts 1–8760 hours. With a filter,
reminders require the article to remain in the feed and still match.

#### Reusable templates and platform overrides

Save a template with `PUT /api/automation/templates/news`.

```json
{
  "template": {
    "default": { "text": "{text}", "hashtags": ["news"] },
    "bluesky": { "text": "New today: {text}", "images": [] },
    "linkedIn": { "hashtags": ["development"] }
  }
}
```

Use `GET /api/automation/templates` to list templates. Names are lowercase
slugs up to 64 characters. Remove job references before using
`DELETE /api/automation/templates/news`.

Preview with `POST /api/social-posts`.

```json
{
  "text": "Our release is ready.",
  "templateName": "news",
  "dryRun": true
}
```

For inline overrides, replace `templateName` with `content` containing the
inner template object. Recurring publishing jobs accept `templateName` on
the job definition. One-off posts using `scheduledFor` do not accept either
option.

Each field falls back from `bluesky`, `mastodon` or `linkedIn` to `default`
and then to the original post. Arrays replace existing values. Use `[]` to
clear hashtags or images. Images take an HTTPS `url` and `altText`. Text
supports `{text}`, `{platform}`, `{source}`, `{title}`, `{url}`, `{author}`
and `{date}` (UTC). Missing titles use the original text, missing dates use
today and missing authors or URLs expand to an empty string.

#### Back up and restore the scheduler

Save the JSON from `GET /api/automation/backup` privately. It includes job
arguments, templates and rules, which may contain sensitive content. Run
history, delivery claims, pause state and app credentials stay outside it.

Send the saved object as `backup` to `POST /api/automation/restore`. For
example, use PowerShell with an authenticated `$headers` dictionary and the
API root in `$api` (including `/api`).

```powershell
$backup = Invoke-RestMethod "$api/automation/backup" -Headers $headers
$plan = @{ backup = $backup; dryRun = $true } | ConvertTo-Json -Depth 32
Invoke-RestMethod "$api/automation/restore" -Method Post -Headers $headers `
    -ContentType 'application/json' -Body $plan
```

Review `create`, `replace`, `skip` and `enabled` before setting `dryRun` to
`false`. Defaults skip existing jobs and disable new ones. Nothing is
deleted. Set `overwriteExisting` to replace definitions, `restoreEnabled`
to take enabled flags from the backup, `restoreTemplates` to merge templates
(replacing matching names) and `restoreRules` to replace publishing rules.
Each switch defaults to false. Up to 100 jobs are written atomically.
Template and rule changes follow as separate writes. Recheck the plan
after a conflict or interrupted restore.

#### Publishing analytics

`GET /api/monitoring/publishing?days=30` summarizes retained delivery history
over 1–365 UTC calendar days including today. The response contains
`overall`, `platforms`, `sources` and active `days`. Each group counts
distinct publications, platform attempts, successes, failures and retries.
Success percentage uses attempts as the denominator. A publication can
appear in several groups. Engagement metrics are unavailable.

#### Weekly GitHub activity and Earth Observatory

Preview the previous complete Monday–Sunday UTC week with
`POST /api/social-posts/github-roundup`.

```json
{
  "repositories": ["barretb/BarretApi", "microsoft/aspire"],
  "dryRun": true
}
```

Specify one to five public repositories. Each active repository gets a
link, default branch commit count, merged pull request count and latest
stable release when available. Public GitHub rate limits apply. The reader
checks up to 100 commits, 300 recently updated closed pull requests and
100 releases per repository. A trailing `+` marks a lower bound.

Send `{"dryRun":true}` to `POST /api/social-posts/earth-observatory` for
the latest eligible [NASA image](https://science.nasa.gov/earth/earth-observatory/subscribe/feeds/),
with source attribution, article link and alt text.

Both endpoints accept an optional `platforms` array and default to preview.
Check `status`, `text` and platform `results`. To publish, repeat the request
with `dryRun: false` and the returned `key`. A key identifies the article
or repository set and week. It does not freeze GitHub counts. A changed
key or an existing claim returns HTTP 409. Manual and recurring posts
share claims across platforms. Retry failed deliveries from post history.
See [job examples](docs/JOB_SCHEDULER.md#source-jobs) for scheduling.

### GitHub release announcements

Preview a public release, publish a selected version, or monitor a repository
from a recurring job. BarretApi uses the public [GitHub releases API](https://docs.github.com/en/rest/releases/releases#list-releases)
without sending your OAuth token. No repository sync or additional secrets
are required. GitHub's unauthenticated rate limits apply across repositories.

#### Preview a release

```http
POST /api/social-posts/github-release
X-Api-Key: <your-api-key>
Content-Type: application/json

{
  "repository": "microsoft/aspire",
  "platforms": ["bluesky", "mastodon"],
  "dryRun": true
}
```

The endpoint defaults to a preview of the newest eligible release by
publication time. It considers the first 100 releases returned by GitHub.
Drafts, unpublished releases and tags without a release are excluded.
A preview neither claims the release nor writes publishing history.

| Field | Behavior |
|---|---|
| `repository` | Required public GitHub repository in `owner/repo` form. |
| `releaseId` | Positive GitHub release ID. Required to publish directly. Omit for recurring jobs. |
| `dryRun` | Defaults to true on the endpoint and false for a configured job. |
| `includePrereleases` | Defaults to false. Set true to consider prereleases as well as stable releases. |
| `includeCard` | Defaults to true. Generates a 1200 × 630 branded card with the release name, tag and repository. |
| `platforms` | Array of `bluesky`, `mastodon` or `linkedin`. Omit or pass an empty array for all configured platforms. |
| `template` | Optional text up to 1,000 characters. Include `{url}`. Other placeholders are `{repository}`, `{tag}`, `{name}`, `{type}` and `{summary}`. |

The default post includes the release type, repository, tag, a short
summary and the release URL. The summary takes up to two lines from the
notes, skips headings and fenced code, removes common Markdown formatting
and limits the excerpt to 160 characters. The release name is the fallback.

A shortened example response follows. Each entry in `results` also contains
the platform-specific text and any image previews or delivery receipts.

```json
{
  "status": "Preview",
  "dryRun": true,
  "repository": "example/project",
  "releaseId": 42,
  "tag": "v2.0",
  "name": "New dashboard",
  "url": "https://github.com/example/project/releases/tag/v2.0",
  "publishedAtUtc": "2026-12-23T12:00:00Z",
  "prerelease": false,
  "text": "GitHub release · example/project v2.0\n\nAdds a dashboard\n\nhttps://github.com/example/project/releases/tag/v2.0",
  "results": [{ "platform": "bluesky", "success": true }]
}
```

#### Announce a selected version

Repeat the same request with the preview's numeric `releaseId`, the same
options and `dryRun` set to false. GitHub metadata is read again, so edits
to that release can change the text. A newer release cannot replace it.

```json
{
  "repository": "example/project",
  "releaseId": 42,
  "platforms": ["bluesky"],
  "dryRun": false
}
```

HTTP 200 indicates a preview or successful delivery. Inspect each preview
result for platform errors. HTTP 207 indicates partial delivery, 400 invalid
input, 404 no matching public release, 409 a prior claim, 422 unavailable
targets or a repository rename and 502 a provider failure. Use the current
owner and repository name after a transfer. GitHub access and rate-limit errors
can return 403 or 429.

#### Schedule release checks

Create one [scheduler job](docs/JOB_SCHEDULER.md) per repository with
`POST /api/jobs` and your API key. This example checks hourly at minute 20.
Replace the repository and set `isEnabled` to true to start publishing.

```json
{
  "name": "project-releases",
  "displayName": "Project releases",
  "jobType": "github-release",
  "cronExpression": "20 * * * *",
  "timeZoneId": "America/New_York",
  "isEnabled": false,
  "argumentsJson": "{\"repository\":\"example/project\",\"platforms\":[\"bluesky\",\"mastodon\"],\"template\":\"{repository} {tag} is out! {summary} {url}\"}"
}
```

Jobs consider releases published from the job creation time onward, including
time spent paused. Each run handles the oldest eligible unclaimed release.
A manual job run can publish even when the job is paused. Set `dryRun` to
true inside `argumentsJson` for a preview-only job.

Before contacting social platforms, the API inserts a repository and release
ID claim in the `githubreleaseclaims` table in the scheduled post storage
account. Direct and scheduled sends share this claim across all platforms.
The claim remains after failures, timeouts or interrupted runs to prevent
duplicate delivery. Check `GET /api/social-posts/history?source=github-release`
and [retry failed platforms from history](#manual-retries-from-history).
If a run was interrupted before history was written, verify the destination
accounts before taking any manual action.

---

### POST /api/social-posts/rss-promotion — Trigger RSS Blog Promotion

New posts, reminders and random archive posts prefer the RSS hero image.
If the URL is missing, the download fails, or the image header is unreadable,
the API generates a social card from the article title and domain. This also
covers oversized downloads and unsupported content types. All platforms
and automatic retries share the same replacement image. If both the download
and card generation fail, the usual failure and retry rules apply.

Use `dryRun: true` on [rss-random](#post-apisocial-postsrss-random--post-random-rss-entry)
to preview the selected image without publishing. Images attached directly
to non-RSS posts keep their existing validation and failure behavior.

Reads the configured RSS feed, posts newly published entries first, then posts any eligible reminder entries. Tracks which entries have been posted using Azure Table Storage to avoid duplicates. Initial posts contain the entry title and URL. Reminder posts are prefixed with *"In case you missed it earlier..."* followed by a blank line before the entry title and URL.

Supports both **standard Atom 2.0 / RSS 2.0 feeds** and the **custom blog feed format**. All entries are eligible regardless of whether they have tags — the same standard feed fallbacks described in the [rss-random endpoint](#post-apisocial-postsrss-random--post-random-rss-entry) apply here (summary, hero image, and tag extraction from standard feed elements).

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |
| **Content-Type** | `application/json` (optional — body may be omitted or empty) |

#### Request Body

All fields are optional. When the body is omitted entirely, the endpoint uses the configured defaults.

| Field | Type | Required | Default | Description |
|---|---|---|---|---|
| `feedUrl` | `string` | No | Server config | URL of the RSS/Atom feed to read. Must be an absolute `http` or `https` URL. Falls back to the configured default when omitted or empty. |
| `header` | `string` | No | _(none)_ | Text prepended to every post (initial and reminder). Separated from the post body by a blank line. |
| `recentDaysWindow` | `int` | No | Server config | Number of days back to look for posts to promote. Must be greater than 0 when provided. Overrides the configured `RecentDaysWindow`. |

#### YouTube channel uploads

Use the existing `rss-promotion` job or endpoint with an HTTPS YouTube
channel feed URL. The [optional YouTube key](#youtube-data-api-v3) enables
the Data API as the primary source. No job edits are required.

```json
{
  "feedUrl": "https://www.youtube.com/feeds/videos.xml?channel_id=UCaciQifLSjfFijQUHrfA6yg",
  "header": "A new video on my YouTube channel...",
  "recentDaysWindow": 3
}
```

The reader looks up the channel's uploads playlist and caches its ID for
24 hours. Each poll reads the first page of up to 50 items. Public uploads
use the video's publication date, title, watch URL, thumbnail, description
and inline hashtags. The promotion window and caption rules stay the same.
Both sources use `yt:video:VIDEO_ID` for duplicate detection.

With no key, the reader uses RSS directly. If the API request fails, times
out or returns unusable metadata, the reader tries the original RSS URL.
An empty list of public uploads is a successful check. If both sources
fail, normal job retries and failure notifications apply. The same reader
also serves `rss-random`. Other feed URLs keep their existing behavior.

#### Example — Default Feed (No Body)

```http
POST /api/social-posts/rss-promotion
```

#### Example — Custom Feed URL with Header

```http
POST /api/social-posts/rss-promotion
Content-Type: application/json

{
  "feedUrl": "https://example.com/custom-feed.xml",
  "header": "Check out this blog post!",
  "recentDaysWindow": 14
}
```

#### Response — 200 OK

```json
{
  "runId": "promo-a1b2c3d4",
  "startedAtUtc": "2026-03-04T10:00:00+00:00",
  "completedAtUtc": "2026-03-04T10:00:05+00:00",
  "entriesEvaluated": 12,
  "newPostsAttempted": 2,
  "newPostsSucceeded": 2,
  "reminderPostsAttempted": 1,
  "reminderPostsSucceeded": 1,
  "entriesSkippedAlreadyPosted": 8,
  "entriesSkippedOutsideWindow": 1,
  "failures": [],
  "lastTwoBlogPosts": [
    {
      "entryIdentity": "https://example.com/blog/post-1",
      "canonicalUrl": "https://example.com/blog/post-1",
      "title": "My Latest Blog Post",
      "publishedAtUtc": "2026-03-03T08:00:00+00:00"
    },
    {
      "entryIdentity": "https://example.com/blog/post-2",
      "canonicalUrl": "https://example.com/blog/post-2",
      "title": "Another Great Post",
      "publishedAtUtc": "2026-03-01T14:30:00+00:00"
    }
  ]
}
```

#### Response — 502 (Feed Read Failed or All Posts Failed)

```json
{
  "runId": "failed-a1b2c3d4",
  "startedAtUtc": "2026-03-04T10:00:00+00:00",
  "completedAtUtc": "2026-03-04T10:00:00+00:00",
  "entriesEvaluated": 0,
  "newPostsAttempted": 0,
  "newPostsSucceeded": 0,
  "reminderPostsAttempted": 0,
  "reminderPostsSucceeded": 0,
  "entriesSkippedAlreadyPosted": 0,
  "entriesSkippedOutsideWindow": 0,
  "failures": [
    {
      "entryIdentity": "rss-feed",
      "canonicalUrl": "",
      "phase": "Initial",
      "platform": "rss-promotion",
      "errorCode": "UNHANDLED_EXCEPTION",
      "errorMessage": "Unable to read RSS feed"
    }
  ],
  "lastTwoBlogPosts": []
}
```

#### Status Codes

| Code | Meaning |
|---|---|
| **200** | Promotion run completed (may include partial failures in the `failures` array). |
| **400** | Invalid blog-promotion configuration. |
| **401** | Missing or invalid `X-Api-Key`. |
| **502** | Feed read failed or all posting attempts failed. |

---

### On This Day

`POST /api/social-posts/on-this-day` finds one article originally published
on this month and day in a previous year. It picks the most recent eligible
article and includes the year, elapsed years, title, link, tags and either
the hero image or a generated social card.

The API defaults to **preview**. Send `{}` to preview today using the
configured blog feed and Eastern time. For a specific anniversary, use
an archive feed and a preview date as shown below.

```http
POST /api/social-posts/on-this-day
X-Api-Key: <your-api-key>
Content-Type: application/json

{
  "feedUrl": "https://barretblake.dev/posts/index.xml",
  "timeZoneId": "America/New_York",
  "previewDate": "2027-12-18",
  "excludeTags": ["draft"],
  "platforms": ["bluesky", "mastodon", "linkedin"],
  "cooldownDays": 180,
  "dryRun": true
}
```

A match returns HTTP 200 with `status` set to `Preview`, the target `date`,
original `publishedDate`, `selectedTitle`, `selectedUrl`, `text` and
per-platform `results` with image previews. A day without a match is
a normal HTTP 200 response.

```json
{
  "status": "NoMatch",
  "dryRun": true,
  "date": "2026-12-22",
  "timeZoneId": "America/New_York",
  "publishedDate": null,
  "selectedTitle": null,
  "selectedUrl": null,
  "text": null,
  "results": []
}
```

- To publish, omit `previewDate` and send `"dryRun": false`. The API checks
  today's matches again. Omitted or empty `platforms` targets every
  configured platform. Partial delivery returns 207, unavailable targets
  return 422, and a feed error or total platform failure returns 502.
- Use an HTTPS feed containing older posts. The reader checks only entries
  in that feed. The original timestamp and today's date use the same time
  zone. Entries with only an update timestamp are excluded. February 29
  matches only earlier leap days.
- `excludeTags` ignores case. The default 180-day cooldown is shared with
  `rss-random`. Set `cooldownDays` to zero to disable that history check.
  If recent deliveries exclude every match, the status is `Cooldown`.
- For daily runs, create an
  [On This Day job](docs/JOB_SCHEDULER.md#on-this-day-jobs).
  Scheduled jobs default to live delivery.

---

### POST /api/social-posts/rss-random — Post Random RSS Entry

Selects one eligible article after applying tag, age and cooldown filters.
The post includes the archive heading, title, URL, hashtags and either the
hero image or a generated social card.

The API and scheduled `rss-random` jobs use a **180-day cooldown** by default.
A recorded archive delivery on any platform excludes the article across all
platforms. This includes partial successes and successful retries. Failed
attempts without a publication receipt and dry runs leave the article eligible.
Matching uses the article URL from posting history and, for new records,
the feed and entry identity. The cooldown depends on retained posting history.

Set `cooldownDays` between 0 and 36500 in a request or job's arguments.
Zero disables the filter. If every eligible entry is cooling down, the API
returns HTTP 422 and the scheduler records a successful skip. Use the following
request to preview a selection. A later live run makes a fresh random choice.

```json
{
  "feedUrl": "https://barretblake.dev/posts/index.xml",
  "cooldownDays": 180,
  "dryRun": true
}
```

Supports both **standard Atom 2.0 / RSS 2.0 feeds** and the **custom blog feed format** with `https://barretblake.dev/ns/` namespace extensions. When custom extensions are absent, the endpoint falls back to standard feed elements:

- **Summary**: Prefers `<summary>`, falls back to Atom `<content>`. HTML is stripped to plain text automatically.
- **Hero image**: Prefers custom `<hero>` extension, falls back to enclosure links with `image/*` media type, then Media RSS `<media:thumbnail>` / `<media:content>`.
- **Tags**: Prefers custom `<tags>` extension, falls back to standard `<category>` elements. All entries are eligible regardless of whether they have tags.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |
| **Content-Type** | `application/json` |

#### Request Body

| Field | Type | Required | Default | Description |
|---|---|---|---|---|
| `feedUrl` | `string` | Yes | — | Absolute URL of the RSS feed (`http` or `https`). |
| `platforms` | `string[]` | No | All configured | Target platforms: `bluesky`, `mastodon`, `linkedin`. |
| `excludeTags` | `string[]` | No | `[]` | Tags to exclude (case-insensitive match against entry tags). |
| `maxAgeDays` | `int` | No | No limit | Only include entries published within this many days. Must be > 0. |
| `cooldownDays` | `int` | No | 180 | Days between archive reposts. |
| `dryRun` | `boolean` | No | false | Preview selection and images. |
| `header` | `string` | No | — | Optional header text prepended between the leader line and the entry title. |

#### Example — Minimal Request

```bash
curl -s -X POST https://localhost:7042/api/social-posts/rss-random \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: YOUR_API_KEY" \
  -d '{
    "feedUrl": "https://example.com/blog/feed.xml"
  }'
```

#### Example — With Filters and Header

```bash
curl -s -X POST https://localhost:7042/api/social-posts/rss-random \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: YOUR_API_KEY" \
  -d '{
    "feedUrl": "https://example.com/blog/feed.xml",
    "platforms": ["bluesky", "mastodon"],
    "excludeTags": ["personal", "draft"],
    "maxAgeDays": 30,
    "header": "Check this out!"
  }'
```

#### Response — 200 (All Platforms Succeeded)

```json
{
  "selectedTitle": "Building APIs with .NET Aspire",
  "selectedUrl": "https://example.com/blog/aspire-apis",
  "results": [
    {
      "platform": "bluesky",
      "success": true,
      "postId": "at://did:plc:abc123/app.bsky.feed.post/xyz789",
      "postUrl": "https://bsky.app/profile/handle.bsky.social/post/xyz789",
      "shortenedText": "From the archives...\n\nBuilding APIs with .NET Aspire\nhttps://example.com/blog/aspire-apis #dotnet #aspire"
    },
    {
      "platform": "mastodon",
      "success": true,
      "postId": "109876543210",
      "postUrl": "https://mastodon.social/@you/109876543210",
      "shortenedText": "From the archives...\n\nBuilding APIs with .NET Aspire\nhttps://example.com/blog/aspire-apis #dotnet #aspire"
    }
  ],
  "postedAt": "2026-03-04T12:00:00+00:00"
}
```

#### Response — 207 (Partial Success)

```json
{
  "selectedTitle": "Building APIs with .NET Aspire",
  "selectedUrl": "https://example.com/blog/aspire-apis",
  "results": [
    {
      "platform": "bluesky",
      "success": true,
      "postId": "at://did:plc:abc123/app.bsky.feed.post/xyz789",
      "postUrl": "https://bsky.app/profile/handle.bsky.social/post/xyz789",
      "shortenedText": "From the archives...\n\nBuilding APIs with .NET Aspire\nhttps://example.com/blog/aspire-apis #dotnet #aspire"
    },
    {
      "platform": "mastodon",
      "success": false,
      "error": "Authentication failed",
      "errorCode": "AUTH_FAILED"
    }
  ],
  "postedAt": "2026-03-04T12:00:00+00:00"
}
```

#### Status Codes

| Code | Meaning |
|---|---|
| **200** | All targeted platforms succeeded. |
| **207** | Partial success — at least one platform succeeded and at least one failed. |
| **400** | Request validation failed (missing `feedUrl`, invalid URL, invalid platform, `maxAgeDays` ≤ 0). |
| **401** | Missing or invalid `X-Api-Key`. |
| **422** | No eligible entries remain after filtering. |
| **502** | Feed could not be read, or all targeted platform posts failed. |

---

### POST /api/social-posts/tips — Add Tip of the Day

Adds one or more categorized tips to Azure Table Storage. New tips start with `lastPostedDate = null`, making them eligible for future tip-of-the-day posting.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |
| **Content-Type** | `application/json` |

#### Request Body

| Field | Type | Required | Description |
|---|---|---|---|
| `category` | `string` | Yes | Tip category used for later random selection. |
| `tips` | `object[]` | Yes | One or more tip objects. Maximum 100 per request. |
| `tips[].tip` | `string` | Yes | Tip text to post. |
| `tips[].moreInfoUrl` | `string` | No | Optional HTTP/HTTPS URL appended to the post. |

```http
POST /api/social-posts/tips
X-Api-Key: <your-api-key>
Content-Type: application/json
```

```json
{
  "category": "dotnet",
  "tips": [
    {
      "tip": "Prefer file-scoped namespaces for new C# files.",
      "moreInfoUrl": "https://learn.microsoft.com/dotnet/csharp/language-reference/keywords/namespace"
    },
    {
      "tip": "Use primary constructors when they make dependencies obvious."
    }
  ]
}
```

#### Status Codes

| Code | Meaning |
|---|---|
| **201** | Tips were added. |
| **400** | Request validation failed. |
| **401** | Missing or invalid `X-Api-Key`. |

---

### POST /api/social-posts/tips/post — Post Tip of the Day

Randomly selects an eligible tip from Azure Table Storage for the requested category, posts it to selected social platforms, then updates `lastPostedDate` when at least one platform succeeds. Eligible tips have `lastPostedDate = null` or were last posted before the configured cooldown window, which defaults to 180 days.

The generated social text uses this format:

```text
leader
tip
optional URL
```

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |
| **Content-Type** | `application/json` |
| **Platforms** | `bluesky`, `mastodon`, `linkedin`; omit or empty for all configured platforms |

#### Request Body

| Field | Type | Required | Default | Description |
|---|---|---|---|---|
| `category` | `string` | Yes | — | Category to select tips from. |
| `platforms` | `string[]` | No | All configured platforms | Social platforms to publish to. |
| `leader` | `string` | No | — | Optional first line of the social post. |

```http
POST /api/social-posts/tips/post
X-Api-Key: <your-api-key>
Content-Type: application/json
```

```json
{
  "category": "dotnet",
  "platforms": ["bluesky", "mastodon"],
  "leader": "Tip of the day"
}
```

#### Status Codes

| Code | Meaning |
|---|---|
| **200** | All targeted platforms succeeded. |
| **207** | Partial success — at least one platform succeeded and at least one failed. |
| **400** | Request validation failed. |
| **401** | Missing or invalid `X-Api-Key`. |
| **422** | No eligible tips found for the requested category. |
| **502** | All targeted platforms failed to post. |

---

### POST /api/social-posts/nasa-apod — Post NASA APOD to Social Platforms

Fetches the NASA Astronomy Picture of the Day and posts it to selected social media platforms. Supports image and video APODs, with automatic image resizing and copyright attribution.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |
| **Content-Type** | `application/json` |

#### Request Body

| Field | Type | Required | Description |
|---|---|---|---|
| `date` | `string` | No | Date in `YYYY-MM-DD` format. Defaults to today. Must be between `1995-06-16` and today. |
| `platforms` | `string[]` | No | Target platforms: `bluesky`, `mastodon`, `linkedin`. Defaults to all configured. |

#### Example — Post Today's APOD to All Platforms

```http
POST /api/social-posts/nasa-apod
```

```json
{}
```

#### Example — Post a Specific Date to Selected Platforms

```http
POST /api/social-posts/nasa-apod
```

```json
{
  "date": "2026-02-14",
  "platforms": ["bluesky", "mastodon"]
}
```

#### Response — 200 OK (All Platforms Succeeded)

```json
{
  "title": "The Aurora Tree",
  "date": "2026-03-08",
  "mediaType": "image",
  "imageUrl": "https://apod.nasa.gov/apod/image/2603/AuroraTree_Wallace_960.jpg",
  "hdImageUrl": "https://apod.nasa.gov/apod/image/2603/AuroraTree_Wallace_2048.jpg",
  "copyright": "Alyn Wallace",
  "imageAttached": true,
  "imageResized": false,
  "results": [
    {
      "platform": "bluesky",
      "success": true,
      "postId": "at://did:plc:abc123/app.bsky.feed.post/xyz789",
      "postUrl": "https://bsky.app/profile/user/post/xyz789"
    },
    {
      "platform": "mastodon",
      "success": true,
      "postId": "109876543210",
      "postUrl": "https://mastodon.social/@user/109876543210"
    }
  ],
  "postedAt": "2026-03-08T15:30:00Z"
}
```

#### Response — 207 Multi-Status (Partial Success)

```json
{
  "title": "The Aurora Tree",
  "date": "2026-03-08",
  "mediaType": "image",
  "imageUrl": "https://apod.nasa.gov/apod/image/2603/AuroraTree_Wallace_960.jpg",
  "imageAttached": true,
  "imageResized": false,
  "results": [
    {
      "platform": "bluesky",
      "success": true,
      "postId": "at://did:plc:abc123/app.bsky.feed.post/xyz789",
      "postUrl": "https://bsky.app/profile/user/post/xyz789"
    },
    {
      "platform": "mastodon",
      "success": false,
      "error": "Rate limit exceeded",
      "errorCode": "RATE_LIMITED"
    }
  ],
  "postedAt": "2026-03-08T15:30:00Z"
}
```

#### Response — 422 Unprocessable Entity (NASA API Error)

```json
{
  "statusCode": 422,
  "message": "Failed to fetch APOD from NASA API: Response status code does not indicate success: 429 (Too Many Requests)."
}
```

#### Behavior Details

- **Image APOD**: Downloads the image from NASA's hdurl field (url now points to the article), uses the APOD `explanation` field as alt text, attaches the image to the post. The HD image URL is included in the post text.
- **Video APOD**: Treats both video and iframe entries as video. Uses the thumbnail or featured image if available; otherwise posts text-only with the APOD article URL.
- **Copyright**: HTML in titles, explanations, and credits is converted to plain text. If the APOD has a copyright holder, a `Credit: {holder}` line is appended to the post text.
- APOD images and video thumbnails can be up to 16 MiB before resizing. Other URL downloads retain their 1 MiB limit. Both limits apply even when a server omits the content length.
- BarretApi prepares a separate JPEG for each platform, respecting the upload byte limit and Mastodon’s advertised pixel limit. It keeps the original JPEG when it fits. Otherwise it adjusts JPEG quality and dimensions as needed. The response sets `imageResized` to `true` if a platform received a converted or resized image.

#### Status Codes

| Code | Meaning |
|---|---|
| **200** | All targeted platforms succeeded. |
| **207** | Partial success — at least one platform succeeded and at least one failed. |
| **400** | Request validation failed (invalid date format, date out of range, invalid platform). |
| **401** | Missing or invalid `X-Api-Key`. |
| **422** | NASA API returned an error or the APOD could not be fetched. |
| **502** | All targeted platforms failed. |

---

### POST /api/social-posts/satellite — Post Satellite Image

Fetches a satellite image from NASA GIBS (Global Imagery Browse Services) and posts it to selected social media platforms. The image is captured from the Worldview Snapshot API using configurable satellite imagery layers and date.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |
| **Content-Type** | `application/json` |

#### Request Body

| Field | Type | Required | Description |
|---|---|---|---|
| `date` | `string` | No | Date in `YYYY-MM-DD` format. Defaults to yesterday (UTC). Must be within the selected layer’s observation dates and no later than today. |
| `layer` | `string` | No | Defaults to `VIIRS_NOAA21_CorrectedReflectance_TrueColor`. See the archive rules below. |
| `platforms` | `string[]` | No | Target platforms: `bluesky`, `mastodon`, `linkedin`. Defaults to all configured. |
| `title` | `string` | No | Custom title for the post caption. Defaults to `"Satellite view of Ohio"` (configurable default). Max 200 characters. |
| `description` | `string` | No | Custom alt text for the image. Defaults to auto-generated text with date and layer. Max 1000 characters. |
| `bboxSouth` | `number` | No | Southern boundary latitude (-90 to 90). Defaults to `38.40`. Must be less than `bboxNorth`. |
| `bboxWest` | `number` | No | Western boundary longitude (-180 to 180). Defaults to `-84.82`. Must be less than `bboxEast`. |
| `bboxNorth` | `number` | No | Northern boundary latitude (-90 to 90). Defaults to `42.32`. Must be greater than `bboxSouth`. |
| `bboxEast` | `number` | No | Eastern boundary longitude (-180 to 180). Defaults to `-80.52`. Must be greater than `bboxWest`. |
| `imageWidth` | `integer` | No | Snapshot image width in pixels (1–8192). Defaults to `1024`. |
| `imageHeight` | `integer` | No | Snapshot image height in pixels (1–8192). Defaults to `768`. |

#### Supported Layers

NASA ended [Terra MODIS observations](https://mcst.gsfc.nasa.gov/news/terra-modis-end-science) on December 1, 2026. [NOAA-21 and NOAA-20 VIIRS](https://science.nasa.gov/earth/earth-observatory/terras-parting-shot/) continue daily observations through the same Worldview Snapshot API. [Suomi NPP data delivery](https://ladsweb.modaps.eosdis.nasa.gov/missions-and-measurements/viirs/) also ended.

| Layer | Instrument | First date | Last date |
|---|---|---|---|
| `VIIRS_NOAA21_CorrectedReflectance_TrueColor` | VIIRS (NOAA-21, default) | 2023-02-10 | Ongoing |
| `VIIRS_NOAA20_CorrectedReflectance_TrueColor` | VIIRS (NOAA-20) | 2018-01-05 | Ongoing |
| `MODIS_Aqua_CorrectedReflectance_TrueColor` | MODIS (Aqua) | 2002-07-04 | Ongoing |
| `MODIS_Terra_CorrectedReflectance_TrueColor` | MODIS (Terra) | 2000-02-24 | 2026-12-01 |
| `VIIRS_SNPP_CorrectedReflectance_TrueColor` | VIIRS (Suomi NPP) | 2015-11-24 | 2026-11-02 |

- For daily posts, omit `layer`. Undated requests and scheduled jobs pinned to a retired layer use the configured default after the last observation. A retired default falls back to NOAA-21. The response, caption and Worldview link identify the layer used.
- For an archived image, specify both `date` and `layer`. Dates outside that layer’s range return HTTP 400. With the NOAA-21 default, a date before 2023-02-10 and no layer selects Terra.
- Coverage varies by region and date. If Worldview returns a black image, the API returns HTTP 422 without publishing it.

#### Example — Post Yesterday's Image with Defaults

```http
POST /api/social-posts/satellite
```

```json
{}
```

#### Example — Post a Specific Date and Layer

```http
POST /api/social-posts/satellite
```

```json
{
  "date": "2026-02-14",
  "layer": "VIIRS_SNPP_CorrectedReflectance_TrueColor",
  "platforms": ["bluesky", "mastodon"]
}
```

#### Example — Post a Custom Region (Grand Canyon)

```http
POST /api/social-posts/satellite
```

```json
{
  "title": "Satellite view of the Grand Canyon",
  "description": "Aerial satellite image of the Grand Canyon, Arizona, captured by NASA GIBS.",
  "bboxSouth": 35.9,
  "bboxWest": -112.6,
  "bboxNorth": 36.5,
  "bboxEast": -111.6,
  "imageWidth": 1280,
  "imageHeight": 960,
  "platforms": ["bluesky"]
}
```

#### Response — 200 OK (All Platforms Succeeded)

```json
{
  "date": "2026-03-15",
  "layer": "VIIRS_NOAA21_CorrectedReflectance_TrueColor",
  "title": "Satellite view of Ohio",
  "worldviewUrl": "https://worldview.earthdata.nasa.gov/?v=-84.82,38.40,-80.52,42.32&l=VIIRS_NOAA21_CorrectedReflectance_TrueColor&t=2026-03-15",
  "bboxSouth": 38.40,
  "bboxWest": -84.82,
  "bboxNorth": 42.32,
  "bboxEast": -80.52,
  "imageWidth": 1024,
  "imageHeight": 768,
  "imageAttached": true,
  "imageResized": false,
  "results": [
    {
      "platform": "bluesky",
      "success": true,
      "postId": "at://did:plc:abc123/app.bsky.feed.post/xyz789",
      "postUrl": "https://bsky.app/profile/user/post/xyz789"
    },
    {
      "platform": "mastodon",
      "success": true,
      "postId": "109876543210",
      "postUrl": "https://mastodon.social/@user/109876543210"
    }
  ],
  "postedAt": "2026-03-15T15:30:00Z"
}
```

#### Response — 422 Unprocessable Entity (GIBS API Error)

```json
{
  "statusCode": 422,
  "message": "Failed to fetch snapshot from NASA GIBS: GIBS returned an error: Missing or invalid TIME parameter"
}
```

#### Behavior Details

- **Default Date**: Uses yesterday's date (UTC) when no date is specified, since same-day imagery may not yet be available.
- **Custom Region**: Override `bboxSouth`, `bboxWest`, `bboxNorth`, and `bboxEast` to capture any geographic region. Defaults to a preconfigured bounding box.
- **Custom Dimensions**: Override `imageWidth` and `imageHeight` (1–8192) to control the snapshot resolution. Defaults to 1024×768.
- **Image Attachment**: The GIBS snapshot (JPEG, typically 80–400 KB at default resolution) is attached directly to the social post.
- **Post Caption**: Includes the title (customizable), date, layer name, a Worldview link for interactive exploration, and NASA GIBS acknowledgement.
- **Alt Text**: Uses `description` if provided; otherwise auto-generates alt text from the date and layer.
- **Hashtags**: Posts include `#satellite`, `#NASA`, and `#EarthObservation`.
- **Worldview Link**: Each post includes a link to NASA Worldview showing the same view, allowing viewers to explore the imagery interactively.
- **No API Key Required**: NASA GIBS is publicly accessible — no NASA API key is needed.

#### Configuration Overrides

The Aspire AppHost supplies the [NASA GIBS settings](#nasa-gibs). Remove any old Terra default override to follow the active default.

#### Status Codes

| Code | Meaning |
|---|---|
| **200** | All targeted platforms succeeded. |
| **207** | Partial success — at least one platform succeeded and at least one failed. |
| **400** | Request validation failed (invalid date, unsupported layer, invalid platform, bbox out of range, image dimensions out of range, title/description too long). |
| **401** | Missing or invalid `X-Api-Key`. |
| **422** | NASA GIBS returned an error, an unreadable image or a blank snapshot. |
| **502** | All targeted platforms failed. |

---

### Job Scheduler

BarretApi can run its own recurring jobs instead of relying on Power Automate to call these endpoints on a timer. Job definitions live in Azure Table Storage and are fully managed over `/api/jobs*` — create, update, pause, delete, and trigger a run by hand, all without a redeploy. A background tick loop dispatches due jobs to handlers that wrap the same services the `/api/social-posts/*` endpoints above already call, retries failures with backoff, and keeps a durable run history.

`JobScheduler:Enabled` defaults to `false`, so a local `dotnet run` never fires real posts. The Power Automate flows that currently drive this scheduled work are being retired in favor of this scheduler; during the migration, both triggers call the same underlying services, so a flow and its equivalent job can run side by side, and either can be paused independently with no code change.

For an exact three-day schedule, use `"cronExpression": "@every 3d from 2026-12-19T16:00"` and `"timeZoneId": "America/New_York"`. This keeps the job at 4 PM Eastern across daylight saving changes and counts days continuously across month boundaries.

See **[docs/JOB_SCHEDULER.md](docs/JOB_SCHEDULER.md)** for the full endpoint reference, job-type arguments, scheduling rules, configuration table, and migration guide.

> **Production prerequisite:** the `barretapi` Azure Web App must have **Always On** enabled, or App Service unloads the process when idle and the tick loop stops. See [Job Scheduler Configuration](#job-scheduler-configuration) in Production Notes.

---

#### Automated publishing rules

Use `GET /api/automation/publishing-rules` with `X-Api-Key` to inspect the
current rules. All restrictions start disabled. This example sets a
15-minute gap, a seven-day duplicate window and quiet hours from 10 PM
to 7 AM Eastern. Changes take effect without a restart.

```http
PUT /api/automation/publishing-rules
X-Api-Key: <your-api-key>
Content-Type: application/json

{
  "minimumGapMinutes": 15,
  "duplicateWindowDays": 7,
  "quietStart": "22:00:00",
  "quietEnd": "07:00:00",
  "timeZoneId": "America/New_York"
}
```

Pause new automated posts for an hour with this request.

```http
PUT /api/automation/pause
X-Api-Key: <your-api-key>
Content-Type: application/json

{ "durationMinutes": 60 }
```

Use `DELETE /api/automation/pause` to resume early. All four endpoints
return HTTP 200 with the current state on success. For example, during
a pause the response looks like this.

```json
{
  "rules": {
    "minimumGapMinutes": 15,
    "duplicateWindowDays": 7,
    "quietStart": "22:00:00",
    "quietEnd": "07:00:00",
    "timeZoneId": "America/New_York"
  },
  "pausedUntilUtc": "2026-12-23T17:00:00+00:00",
  "lastPublicationUtc": "2026-12-23T15:30:00+00:00",
  "holdReason": "Paused"
}
```

Manual posts, manual job runs, previews, one-off scheduled posts and
deliveries already in progress remain unaffected. See the
[publishing rules reference](docs/JOB_SCHEDULER.md#automated-publishing-rules)
for limits, catch-up behavior and duplicate matching.

#### Scheduler health

Use the API key to see the last successful scheduler pass and current issues.

```http
GET /api/monitoring/scheduler
X-Api-Key: <your-api-key>
```

Example HTTP 200 response

```json
{
  "enabled": true,
  "lastSuccessfulTickUtc": "2026-12-23T13:00:00+00:00",
  "issues": [
    {
      "jobName": "daily-tip",
      "reason": "RepeatedFailures",
      "message": "3 consecutive runs had failures or incomplete deliveries."
    }
  ]
}
```

An empty `issues` array means no problem was detected. A disabled scheduler
reports `enabled: false` and skips checks. The timestamp is null until the
current process completes its first pass.

- **Heartbeat** flags no successful pass for 10 minutes or three tick intervals,
  whichever is longer. Public `GET /health` returns HTTP 503 during this state
  and recovers after the next successful pass. It never includes job names.
- **Overdue** flags an enabled idle job with no next run or one late by the
  same threshold. **Stalled** flags a running job with a missing or expired
  claim, using the scheduler claim timeout.
- **AutoDisabled** flags jobs disabled by the scheduler after a configuration
  error. Saving the job clears the flag. Manual pauses do not set it.
- **RepeatedFailures** flags at least three consecutive unsuccessful runs,
  including partial delivery. Job issues alone do not fail public health.

Checks run in the API process. Detecting a full outage still requires a
separate availability monitor. See [monitoring emails](#monitoring-emails)
for alert timing.

### Reconnect LinkedIn

Bookmark [Reconnect LinkedIn](https://api.barretblake.com/api/linkedin/reconnect)
or open `/api/linkedin/reconnect` on your deployment’s HTTPS origin.
Choose **Reconnect LinkedIn**, sign in with the personal account configured
for posting, and approve access in the same browser within 10 minutes.
The **LinkedIn reconnected** confirmation means the credentials have been
saved. Reconnecting does not publish anything or retry a failed delivery.

Opening the page (`GET`) has no side effects. Its same-origin form
(`POST` to the same path) starts OAuth without an API key and uses the
existing LinkedIn callback. The server checks the new token’s LinkedIn
member ID against the [configured author](#linkedin) before replacing
an existing connection. A different account, missing profile or expired
request leaves stored tokens unchanged. First-time setup and organization
accounts use the API-key flow below.

### GET /api/linkedin/auth — Initiate LinkedIn OAuth Flow

Starts the LinkedIn OAuth authorization flow. Call with the API key from the same HTTPS browser session that will receive the callback. Requests accepting HTML redirect to the provider; JSON requests return an authorization URL.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |

#### Example — Browser

From a page on your API's HTTPS origin, run this in the browser developer console. The browser retains the correlation cookie while navigating to LinkedIn:

```javascript
const response = await fetch("/api/linkedin/auth", {
  headers: { "X-Api-Key": prompt("API key"), "Accept": "application/json" },
  credentials: "same-origin"
});
if (!response.ok) throw new Error("OAuth setup failed");
const { authUrl } = await response.json();
window.location.assign(authUrl);
```

#### Example — API Client

```http
GET /api/linkedin/auth
X-Api-Key: YOUR_API_KEY
Accept: application/json
```

The callback must include the cookie issued to this client. Copying only the authorization URL into a different browser will fail. Prefer the browser example above for interactive setup.

#### Response — 200 OK (API Client)

```json
{
  "authUrl": "https://www.linkedin.com/oauth/v2/authorization?response_type=code&client_id=YOUR_CLIENT_ID&redirect_uri=https%3A%2F%2Fyour-api-host%2Fapi%2Flinkedin%2Fauth%2Fcallback&state=abc123&scope=openid%20profile%20w_member_social"
}
```

---

### GET /api/linkedin/auth/callback — LinkedIn OAuth Callback

Receives the authorization code from LinkedIn after the user approves access. Exchanges the code for access and refresh tokens and persists them to Azure Table Storage.

| Detail | Value |
|---|---|
| **Auth** | None (anonymous) |

This endpoint is called automatically by LinkedIn after authorization. You do not need to call it manually.

#### Query Parameters

| Parameter | Description |
|---|---|
| `code` | Authorization code from LinkedIn. |
| `state` | Required, single-use value from setup; must match the initiating browser cookie and provider within ten minutes. |
| `error` | Error code if authorization was denied. |
| `error_description` | Human-readable error description. |

#### Response — 200 OK

```json
{
  "success": true,
  "message": "LinkedIn authorization successful. Tokens have been saved."
}
```

#### Response — 400 Bad Request

```json
{
  "success": false,
  "message": "LinkedIn authorization denied: user_cancelled_authorize"
}
```

#### Response — 502 Bad Gateway

```json
{
  "success": false,
  "message": "Token exchange failed: LinkedIn token exchange failed: invalid_grant"
}
```

---

### GET /api/linkedin/profile — Get LinkedIn Profile

Returns your LinkedIn profile info, including the member URN (`sub`) needed for the `LinkedIn:AuthorUrn` configuration value.

| Detail | Value |
|---|---|
| **Auth** | None (anonymous) |

> **Note:** You must complete the LinkedIn OAuth flow (`/api/linkedin/auth`) before calling this endpoint.

#### Example

```http
GET /api/linkedin/profile
```

#### Response — 200 OK

```json
{
  "sub": "abc123def456",
  "name": "John Doe",
  "given_name": "John",
  "family_name": "Doe",
  "picture": "https://media.licdn.com/...",
  "email": "john@example.com"
}
```

Use the `sub` value to construct your `AuthorUrn`: `urn:li:person:<sub>`.

#### Response — 400 (No Tokens)

```json
{
  "error": "No LinkedIn tokens found. Visit /api/linkedin/auth first."
}
```

---

### POST /api/word-cloud — Generate Word Cloud

Generates a PNG word cloud image from the visible text content of a web page. Common English stop words (articles, pronouns, contractions such as "it's" or "I’m" with straight or curly apostrophes, and low-signal filler words such as "far" or "especially") are excluded, possessives are folded into their base word, numbers are ignored, and words are sized proportionally to their frequency on the page.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |
| **Content-Type** | `application/json` |
| **Response Content-Type** | `image/png` |

#### Request Body

| Field | Type | Required | Default | Description |
|---|---|---|---|---|
| `url` | `string` | Yes | — | Absolute HTTP or HTTPS URL of the target web page. |
| `width` | `integer` | No | `800` | Output image width in pixels (200–2000). |
| `height` | `integer` | No | `600` | Output image height in pixels (200–2000). |

#### Example — Default Dimensions

```http
POST /api/word-cloud
```

```json
{
  "url": "https://en.wikipedia.org/wiki/.NET"
}
```

#### Example — Custom Dimensions

```json
{
  "url": "https://en.wikipedia.org/wiki/.NET",
  "width": 1200,
  "height": 800
}
```

#### Response — 200 OK

Binary PNG image data with `Content-Type: image/png`.

```bash
curl -X POST http://localhost:5000/api/word-cloud \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: YOUR_API_KEY" \
  -d '{"url": "https://en.wikipedia.org/wiki/.NET"}' \
  --output word-cloud.png
```

#### Response — 400 (Validation Error)

```json
{
  "statusCode": 400,
  "message": "One or more validation errors occurred.",
  "errors": {
    "url": ["The URL must be a valid absolute HTTP or HTTPS URL."]
  }
}
```

#### Response — 422 (Insufficient Text)

```json
{
  "statusCode": 422,
  "message": "The page contains insufficient text content to generate a word cloud."
}
```

#### Response — 502 (Fetch Failed)

```json
{
  "statusCode": 502,
  "message": "Failed to fetch the web page. The target URL is unreachable or returned an error."
}
```

#### Limits

| Aspect | Value |
|---|---|
| Fetch timeout | 30 seconds |
| Max HTML size | 500 KB |
| Max words in cloud | 100 |
| Min word length | 3 characters |
| Image size range | 200×200 to 2000×2000 px |

---

### POST /api/signboard — Generate Signboard Image

Renders text as a letterboard-style lightbox sign (white board, dark frame, tile letters with occasional red accents) and returns it as a PNG. When `platforms` is supplied, the image is instead posted to the targeted social platforms and a JSON result is returned.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |
| **Content-Type** | `application/json` |
| **Response Content-Type** | `image/png` (generate-only) or `application/json` (posting mode) |

#### Request Body

| Field | Type | Required | Default | Description |
|---|---|---|---|---|
| `text` | `string` | Yes | — | Sign text (max 200 chars). Rendered uppercase. Newlines force line breaks; text auto-wraps otherwise. Supported characters: A–Z, 0–9, space, newline, and `! ? . , ' " & @ # $ % - + / : ;`. |
| `width` | `integer` | No | `1200` | Image width in pixels (400–2000). |
| `height` | `integer` | No | `900` | Image height in pixels (400–2000). |
| `seed` | `integer` | No | Random | Same text + seed + dimensions produce byte-identical output. The seed used is echoed in the `X-Signboard-Seed` response header (PNG mode) or the `seed` field (JSON mode). |
| `platforms` | `string[]` | No | — | When present and non-empty, posts the image to `bluesky`, `mastodon`, and/or `linkedin` and returns JSON results instead of the PNG. |
| `caption` | `string` | No | Sign text | Post body text when posting (max 1000 chars). |
| `hashtags` | `string[]` | No | — | Hashtags appended when posting (no spaces, max 100 chars each). |
| `altText` | `string` | No | Auto | Image alt text when posting (max 1500 chars). Defaults to `A signboard that reads: {text}` where `{text}` is the sign text as passed in, with newlines replaced by spaces. |

#### Example — Generate a PNG

```bash
curl -X POST http://localhost:5000/api/signboard \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: YOUR_API_KEY" \
  -d '{"text": "I USED TO THINK\nI WAS INDECISIVE\nBUT NOW\nI'\''M NOT SURE", "seed": 42}' \
  --output signboard.png
```

#### Example — Generate and Post to Social Platforms

```http
POST /api/signboard
```

```json
{
  "text": "SORRY WE ARE OPEN",
  "platforms": ["bluesky", "mastodon"],
  "caption": "New sign day!",
  "hashtags": ["signboard"],
  "altText": "A signboard that reads: sorry we are open"
}
```

#### Response — 200 OK (Posting Mode)

```json
{
  "width": 1200,
  "height": 900,
  "seed": 42,
  "results": [
    {
      "platform": "bluesky",
      "success": true,
      "postId": "at://did:plc:abc123/app.bsky.feed.post/xyz789",
      "postUrl": "https://bsky.app/profile/handle.bsky.social/post/xyz789"
    },
    {
      "platform": "mastodon",
      "success": true,
      "postId": "109876543210",
      "postUrl": "https://mastodon.social/@you/109876543210"
    }
  ],
  "postedAt": "2026-07-28T12:00:00+00:00"
}
```

#### Status Codes

| Code | Meaning |
|---|---|
| **200** | PNG generated (generate-only) or all targeted platforms succeeded (posting mode). |
| **207** | Partial success — at least one platform succeeded and at least one failed. |
| **400** | Request validation failed (missing/overlong text, unsupported characters, invalid dimensions or platform). |
| **401** | Missing or invalid `X-Api-Key`. |
| **500** | Unexpected error during image generation. |
| **502** | All targeted platforms failed to post. |

---

### GET /api/avatars/random — Generate Random Avatar

Generates a random avatar image using the [DiceBear](https://www.dicebear.com/) API (v9.x). Returns the raw image bytes directly. Optionally specify a style, format, and seed for customization.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |
| **Method** | `GET` |
| **Response Content-Type** | Varies by format (default `image/svg+xml`) |

#### Query Parameters

| Parameter | Type | Required | Default | Description |
|---|---|---|---|---|
| `style` | `string` | No | Random | One of the 31 supported DiceBear styles (e.g., `pixel-art`, `adventurer`, `bottts`). |
| `format` | `string` | No | `svg` | Output format: `svg`, `png`, `jpg`, `webp`, or `avif`. |
| `seed` | `string` | No | Random GUID | Seed for reproducible avatars. Max 256 characters. Same seed + style = same avatar. |

#### Supported Styles

`adventurer`, `adventurer-neutral`, `avataaars`, `avataaars-neutral`, `big-ears`, `big-ears-neutral`, `big-smile`, `bottts`, `bottts-neutral`, `croodles`, `croodles-neutral`, `dylan`, `fun-emoji`, `glass`, `icons`, `identicon`, `initials`, `lorelei`, `lorelei-neutral`, `micah`, `miniavs`, `notionists`, `notionists-neutral`, `open-peeps`, `personas`, `pixel-art`, `pixel-art-neutral`, `rings`, `shapes`, `thumbs`, `toon-head`

#### Example — Random Avatar (Default SVG)

```bash
curl http://localhost:5000/api/avatars/random \
  -H "X-Api-Key: YOUR_API_KEY" \
  --output avatar.svg
```

#### Example — Specific Style and Format

```bash
curl "http://localhost:5000/api/avatars/random?style=pixel-art&format=png" \
  -H "X-Api-Key: YOUR_API_KEY" \
  --output avatar.png
```

#### Example — Reproducible Avatar with Seed

```bash
curl "http://localhost:5000/api/avatars/random?seed=john-doe&style=bottts&format=webp" \
  -H "X-Api-Key: YOUR_API_KEY" \
  --output avatar.webp
```

#### Response — 200 OK

Binary image data with the appropriate `Content-Type` header:

| Format | Content-Type |
|---|---|
| `svg` | `image/svg+xml` |
| `png` | `image/png` |
| `jpg` | `image/jpeg` |
| `webp` | `image/webp` |
| `avif` | `image/avif` |

#### Response — 400 (Validation Error)

```json
{
  "statusCode": 400,
  "message": "One or more validation errors occurred.",
  "errors": {
    "style": ["'Style' must be one of the supported styles: adventurer, adventurer-neutral, ..."]
  }
}
```

#### Response — 502 (Upstream Service Unavailable)

```json
{
  "statusCode": 502,
  "message": "The avatar generation service is temporarily unavailable."
}
```

#### Status Codes

| Code | Meaning |
|---|---|
| **200** | Avatar image generated successfully. |
| **400** | Invalid style, format, or seed (exceeds 256 chars). |
| **401** | Missing or invalid `X-Api-Key`. |
| **502** | DiceBear API is unreachable or returned an error. |

---

### GET /api/github/auth — Initiate GitHub OAuth Flow

Starts the GitHub OAuth authorization flow. Call with the API key from the same HTTPS browser session that will receive the callback. Requests accepting HTML redirect to the provider; JSON requests return an authorization URL.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |

#### Example — Browser

From a page on your API's HTTPS origin, run this in the browser developer console. The browser retains the correlation cookie while navigating to GitHub:

```javascript
const response = await fetch("/api/github/auth", {
  headers: { "X-Api-Key": prompt("API key"), "Accept": "application/json" },
  credentials: "same-origin"
});
if (!response.ok) throw new Error("OAuth setup failed");
const { authUrl } = await response.json();
window.location.assign(authUrl);
```

#### Example — API Client

```http
GET /api/github/auth
X-Api-Key: YOUR_API_KEY
Accept: application/json
```

The callback must include the cookie issued to this client. Copying only the authorization URL into a different browser will fail. Prefer the browser example above for interactive setup.

#### Response — 200 OK (API Client)

```json
{
  "authUrl": "https://github.com/login/oauth/authorize?client_id=YOUR_CLIENT_ID&redirect_uri=https%3A%2F%2Fyour-api-host%2Fapi%2Fgithub%2Fauth%2Fcallback&scope=repo&state=abc123"
}
```

---

### GET /api/github/auth/callback — GitHub OAuth Callback

Receives the authorization code from GitHub after the user approves access. Exchanges the code for an access token, retrieves the user profile, and persists the token to Azure Table Storage.

| Detail | Value |
|---|---|
| **Auth** | None (anonymous) |

This endpoint is called automatically by GitHub after authorization. You do not need to call it manually.

#### Query Parameters

| Parameter | Description |
|---|---|
| `code` | Authorization code from GitHub. |
| `state` | Required, single-use value from setup; must match the initiating browser cookie and provider within ten minutes. |
| `error` | Error code if authorization was denied. |
| `error_description` | Human-readable error description. |

#### Response — 200 OK

```json
{
  "username": "octocat",
  "status": "connected",
  "scope": "repo"
}
```

#### Response — 400 Bad Request

```json
{
  "statusCode": 400,
  "message": "GitHub authorization denied: access_denied"
}
```

---

### GET /api/github/profile — Get GitHub Profile

Returns the currently connected GitHub user info, or indicates no connection exists.

| Detail | Value |
|---|---|
| **Auth** | None (anonymous) |

#### Example

```http
GET /api/github/profile
```

#### Response — 200 OK (Connected)

```json
{
  "username": "octocat",
  "connected": true,
  "scope": "repo",
  "connectedAtUtc": "2026-03-25T14:00:00Z"
}
```

#### Response — 200 OK (Not Connected)

```json
{
  "username": null,
  "connected": false,
  "scope": null,
  "connectedAtUtc": null
}
```

---

### POST /api/github/repos/sync — Sync GitHub Repositories

Fetches all repositories owned by the authenticated GitHub user and stores them locally, replacing any previously stored data.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |

#### Example

```http
POST /api/github/repos/sync
X-Api-Key: YOUR_API_KEY
```

#### Response — 200 OK

```json
{
  "count": 42,
  "syncedAtUtc": "2026-03-25T14:35:00Z",
  "username": "octocat"
}
```

#### Response — 401 Unauthorized

```json
{
  "statusCode": 401,
  "message": "GitHub authentication required. Visit /api/github/auth to connect."
}
```

#### Response — 429 Too Many Requests

```json
{
  "statusCode": 429,
  "message": "GitHub API rate limit exceeded. Resets at 2026-03-25T15:00:00Z."
}
```

#### Response — 502 Bad Gateway

```json
{
  "statusCode": 502,
  "message": "GitHub API error: 500 — Internal Server Error"
}
```

---

### GET /api/github/repos — List GitHub Repositories

Returns all locally stored GitHub repositories.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |

#### Example

```http
GET /api/github/repos
X-Api-Key: YOUR_API_KEY
```

#### Response — 200 OK

```json
{
  "repositories": [
    {
      "name": "my-repo",
      "fullName": "octocat/my-repo",
      "description": "A sample repository",
      "isPrivate": false,
      "defaultBranch": "main",
      "htmlUrl": "https://github.com/octocat/my-repo",
      "updatedAtUtc": "2026-03-20T10:00:00Z"
    }
  ],
  "count": 1,
  "syncedAtUtc": "2026-03-25T14:35:00Z"
}
```

#### Response — 200 OK (No Repositories Synced)

```json
{
  "repositories": [],
  "count": 0,
  "syncedAtUtc": null
}
```

---

### GET /api/github/repos/{name} — Get Repository Details

Returns details for a single stored repository by name.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |

#### Path Parameters

| Parameter | Type | Required | Description |
|---|---|---|---|
| `name` | `string` | Yes | Repository name (e.g., `my-repo`) |

#### Example

```http
GET /api/github/repos/my-repo
X-Api-Key: YOUR_API_KEY
```

#### Response — 200 OK

```json
{
  "name": "my-repo",
  "fullName": "octocat/my-repo",
  "description": "A sample repository",
  "isPrivate": false,
  "defaultBranch": "main",
  "htmlUrl": "https://github.com/octocat/my-repo",
  "updatedAtUtc": "2026-03-20T10:00:00Z",
  "syncedAtUtc": "2026-03-25T14:35:00Z"
}
```

#### Response — 404 Not Found

```json
{
  "statusCode": 404,
  "message": "Repository 'unknown-repo' not found. Run POST /api/github/repos/sync to refresh."
}
```

---

### POST /api/github/repos/{name}/issues — Create GitHub Issue

Creates a new issue on the specified GitHub repository.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |
| **Content-Type** | `application/json` |

#### Path Parameters

| Parameter | Type | Required | Description |
|---|---|---|---|
| `name` | `string` | Yes | Repository name (e.g., `my-repo`) |

#### Request Body

| Field | Type | Required | Description |
|---|---|---|---|
| `title` | `string` | Yes | Issue title. |
| `body` | `string` | No | Issue body (Markdown supported). |
| `labels` | `string[]` | No | List of label names to apply. |

#### Example — Minimal

```http
POST /api/github/repos/my-repo/issues
X-Api-Key: YOUR_API_KEY
Content-Type: application/json
```

```json
{
  "title": "Fix login page styling"
}
```

#### Example — Full

```http
POST /api/github/repos/my-repo/issues
X-Api-Key: YOUR_API_KEY
Content-Type: application/json
```

```json
{
  "title": "Add dark mode support",
  "body": "## Description\n\nUsers have requested a dark mode option.",
  "labels": ["enhancement", "ui"]
}
```

#### Response — 201 Created

```json
{
  "number": 42,
  "title": "Add dark mode support",
  "htmlUrl": "https://github.com/octocat/my-repo/issues/42",
  "state": "open"
}
```

#### Response — 400 Bad Request

```json
{
  "statusCode": 400,
  "message": "One or more validation errors occurred.",
  "errors": {
    "title": ["'title' must not be empty."]
  }
}
```

#### Response — 404 Not Found

```json
{
  "statusCode": 404,
  "message": "Repository 'unknown-repo' not found. Run POST /api/github/repos/sync to refresh."
}
```

#### Response — 401 Unauthorized

```json
{
  "statusCode": 401,
  "message": "GitHub authentication required. Visit /api/github/auth to connect."
}
```

#### Response — 429 Too Many Requests

```json
{
  "statusCode": 429,
  "message": "GitHub API rate limit exceeded. Resets at 2026-03-25T15:00:00Z."
}
```

#### Response — 502 Bad Gateway

```json
{
  "statusCode": 502,
  "message": "GitHub API error: 422 — Validation Failed (Issues are disabled for this repository)"
}
```

---

### POST /api/hero-image — Generate Hero Image

Composites a 1280×720 PNG hero image with title (and optional subtitle) overlaid on a faded background, with the author's face in the lower-right and logo in the lower-left. Returns the PNG as binary image data.

| Detail | Value |
|---|---|
| **Auth** | `X-Api-Key` header |
| **Content-Type** | `multipart/form-data` |
| **Response** | `image/png` binary (1280×720) |

#### Request Fields

| Field | Type | Required | Constraints |
|---|---|---|---|
| `title` | `string` | **Yes** | Non-empty, max 200 characters |
| `subtitle` | `string` | No | Max 300 characters |
| `backgroundImage` | `file` | No | JPEG or PNG, max 10 MB |

#### Example — Title Only

```http
POST /api/hero-image
X-Api-Key: YOUR_API_KEY
Content-Type: multipart/form-data
```

```bash
curl -X POST http://localhost:5000/api/hero-image \
  -H "X-Api-Key: YOUR_API_KEY" \
  -F "title=Getting Started with .NET 10" \
  -o hero.png
```

#### Example — Title and Subtitle

```bash
curl -X POST http://localhost:5000/api/hero-image \
  -H "X-Api-Key: YOUR_API_KEY" \
  -F "title=Blazor Deep Dive" \
  -F "subtitle=Part 3: Component Lifecycle" \
  -o hero.png
```

#### Example — Custom Background

```bash
curl -X POST http://localhost:5000/api/hero-image \
  -H "X-Api-Key: YOUR_API_KEY" \
  -F "title=Azure Functions" \
  -F "backgroundImage=@my-background.jpg" \
  -o hero.png
```

#### Response — 200 OK

Binary PNG image data (1280×720). Set the `Accept` header or rely on `Content-Type: image/png` to handle the binary response.

#### Response — 400 Bad Request

```json
{
  "statusCode": 400,
  "message": "One or more validation errors occurred.",
  "errors": {
    "title": ["Title is required."]
  }
}
```

#### Response — 422 Unprocessable Entity

Returned when a background image file is uploaded but cannot be decoded as a valid image.

```json
{
  "statusCode": 422,
  "message": "Failed to decode custom background image."
}
```

#### Response — 500 Internal Server Error

```json
{
  "statusCode": 500,
  "message": "An unexpected error occurred during image generation."
}
```

---

## Configuration

All configuration is managed through the **Aspire AppHost** project. Do not add `appsettings.json` entries in other projects. Use **User Secrets** in the AppHost for sensitive values during development.

Each setting has up to three identifiers:

| Name | Format | Example | Used In |
|---|---|---|---|
| **Config Key** | Colon-separated | `Bluesky:Handle` | `IOptions<T>`, `appsettings.json` |
| **Aspire Parameter** | Kebab-case | `bluesky-handle` | `builder.AddParameter()`, User Secrets |
| **Environment Variable** | Double-underscore | `Bluesky__Handle` | `.WithEnvironment()`, Azure App Service, containers |

Settings shown with `—` for the Aspire parameter are hardcoded in the AppHost (e.g., connection strings that use Azurite locally).

### Platform Credentials

#### Bluesky

| Config Key | Aspire Parameter | Environment Variable | Required | Description |
|---|---|---|---|---|
| `Bluesky:Handle` | `bluesky-handle` | `Bluesky__Handle` | Yes | Your Bluesky handle (e.g., `your-handle.bsky.social`). |
| `Bluesky:AppPassword` | `bluesky-app-password` | `Bluesky__AppPassword` | Yes | App password generated from Bluesky settings. |
| `Bluesky:ServiceUrl` | — | `Bluesky__ServiceUrl` | No | Defaults to `https://bsky.social`. Hardcoded in AppHost. |

#### Mastodon

| Config Key | Aspire Parameter | Environment Variable | Required | Description |
|---|---|---|---|---|
| `Mastodon:InstanceUrl` | `mastodon-instance-url` | `Mastodon__InstanceUrl` | Yes | Your Mastodon instance URL (e.g., `https://mastodon.social`). |
| `Mastodon:AccessToken` | `mastodon-access-token` | `Mastodon__AccessToken` | Yes | Access token from your Mastodon application. |

#### LinkedIn

| Config Key | Aspire Parameter | Environment Variable | Required | Description |
|---|---|---|---|---|
| `LinkedIn:ClientId` | `linkedin-client-id` | `LinkedIn__ClientId` | Yes | OAuth application client ID. |
| `LinkedIn:ClientSecret` | `linkedin-client-secret` | `LinkedIn__ClientSecret` | Yes | OAuth application client secret. |
| `LinkedIn:AuthorUrn` | `linkedin-author-urn` | `LinkedIn__AuthorUrn` | Yes | URN of the posting author (e.g., `urn:li:person:abc123`). |
| `LinkedIn:ApiBaseUrl` | `linkedin-api-base-url` | `LinkedIn__ApiBaseUrl` | No | Defaults to `https://api.linkedin.com`. |
| `LinkedIn:OAuthBaseUrl` | `linkedin-oauth-base-url` | `LinkedIn__OAuthBaseUrl` | No | Defaults to `https://www.linkedin.com`. |
| `LinkedIn:TokenStorage:ConnectionString` | — | `LinkedIn__TokenStorage__ConnectionString` | No | Azure Table Storage connection string. Hardcoded to Azurite in AppHost. |
| `LinkedIn:TokenStorage:TableName` | `linkedin-token-storage-table-name` | `LinkedIn__TokenStorage__TableName` | No | Defaults to `linkedintokens`. |

#### GitHub

| Config Key | Aspire Parameter | Environment Variable | Required | Description |
|---|---|---|---|---|
| `GitHub:ClientId` | `github-client-id` | `GitHub__ClientId` | Yes | GitHub OAuth application client ID. |
| `GitHub:ClientSecret` | `github-client-secret` | `GitHub__ClientSecret` | Yes | GitHub OAuth application client secret. |
| `GitHub:ApiBaseUrl` | `github-api-base-url` | `GitHub__ApiBaseUrl` | No | Defaults to `https://api.github.com`. |
| `GitHub:OAuthBaseUrl` | `github-oauth-base-url` | `GitHub__OAuthBaseUrl` | No | Defaults to `https://github.com`. |
| `GitHub:TokenStorage:ConnectionString` | — | `GitHub__TokenStorage__ConnectionString` | No | Azure Table Storage connection string. Hardcoded to Azurite in AppHost. |
| `GitHub:TokenStorage:TableName` | `github-token-storage-table-name` | `GitHub__TokenStorage__TableName` | No | Defaults to `githubtokens`. |
| `GitHub:RepoStorage:ConnectionString` | — | `GitHub__RepoStorage__ConnectionString` | No | Azure Table Storage connection string. Hardcoded to Azurite in AppHost. |
| `GitHub:RepoStorage:TableName` | `github-repo-storage-table-name` | `GitHub__RepoStorage__TableName` | No | Defaults to `githubrepositories`. |

### API Authentication

| Config Key | Aspire Parameter | Environment Variable | Required | Description |
|---|---|---|---|---|
| `Auth:ApiKey` | `auth-api-key` | `Auth__ApiKey` | Yes | The API key clients must send in the `X-Api-Key` header. |

### YouTube Data API v3

|Config Key|Aspire Parameter|Environment Variable|Required|Default|Description|
|---|---|---|---|---|---|
|`YouTube:ApiKey`|`youtube-api-key`|`YouTube__ApiKey`|No|—|Public uploads|

1. Enable [YouTube Data API v3][yt-api] in your Google Cloud project.
2. [Create an API key][yt-key] and restrict it to YouTube Data API v3.
3. In Azure App Service, open **barretapi → Settings → Environment
   variables → App settings**. Add `YouTube__ApiKey` with the key as its
   value, then apply the changes. Keep the secret out of job arguments.
4. After the next poll, check logs for `public uploads from YouTube Data API`
   or `Falling back to RSS`. A successful job can use either source.

For local runs, set `Parameters:youtube-api-key` in the AppHost user secrets.
With the playlist ID cached, a 15-minute schedule normally uses one
[playlist request][yt-playlist] per poll, about 96 quota units per day
plus playlist lookups and retries.

[yt-api]: https://console.cloud.google.com/apis/library/youtube.googleapis.com
[yt-key]: https://developers.google.com/youtube/data/guides/authentication
[yt-playlist]: https://developers.google.com/youtube/data/guides/implementation/videos

### Blog Promotion (RSS)

| Config Key | Aspire Parameter | Environment Variable | Required | Default | Description |
|---|---|---|---|---|---|
| `BlogPromotion:FeedUrl` | `blog-promotion-feed-url` | `BlogPromotion__FeedUrl` | Yes | — | Absolute URL of the RSS feed. |
| `BlogPromotion:RecentDaysWindow` | `blog-promotion-recent-days-window` | `BlogPromotion__RecentDaysWindow` | No | `7` | Days to look back for new entries. |
| `BlogPromotion:EnableReminderPosts` | `blog-promotion-enable-reminder-posts` | `BlogPromotion__EnableReminderPosts` | No | `false` | Post reminders for previously promoted entries. |
| `BlogPromotion:ReminderDelayHours` | `blog-promotion-reminder-delay-hours` | `BlogPromotion__ReminderDelayHours` | No | `24` | Hours before a reminder is eligible. |
| `BlogPromotion:TableStorage:ConnectionString` | — | `BlogPromotion__TableStorage__ConnectionString` | No | — | Azure Table Storage connection string. Hardcoded to Azurite in AppHost. |
| `BlogPromotion:TableStorage:AccountEndpoint` | — | — | No | — | Azure Table Storage account endpoint (when ConnectionString is not set). |
| `BlogPromotion:TableStorage:TableName` | `blog-promotion-table-storage-table-name` | `BlogPromotion__TableStorage__TableName` | No | `blogpostpromotions` | Table name for promotion tracking records. |
| `BlogPromotion:TableStorage:PartitionKey` | `blog-promotion-table-storage-partition-key` | `BlogPromotion__TableStorage__PartitionKey` | No | `blog-promotion` | Partition key for promotion records. |

### Scheduled Social Posts

Scheduled posts are stored in Azure Table Storage and processed on-demand via `/api/social-posts/scheduled/process`. At least one storage option must be configured.

| Config Key | Aspire Parameter | Environment Variable | Required | Default | Description |
|---|---|---|---|---|---|
| `ScheduledSocialPost:MaxBatchSize` | `scheduled-social-post-max-batch-size` | `ScheduledSocialPost__MaxBatchSize` | No | `100` | Max posts to process per request (1–1000). |
| `ScheduledSocialPost:TableStorage:ConnectionString` | — | `ScheduledSocialPost__TableStorage__ConnectionString` | No* | — | Azure Table Storage connection string. **See note below.** |
| `ScheduledSocialPost:TableStorage:AccountEndpoint` | — | `ScheduledSocialPost__TableStorage__AccountEndpoint` | No* | — | Azure Table Storage account endpoint (e.g., `https://myaccount.table.core.windows.net`). Use with managed identity. |
| `ScheduledSocialPost:TableStorage:TableName` | `scheduled-social-post-table-storage-table-name` | `ScheduledSocialPost__TableStorage__TableName` | No | `scheduledsocialposts` | Table name for scheduled post records. |
| `ScheduledSocialPost:TableStorage:PartitionKey` | `scheduled-social-post-table-storage-partition-key` | `ScheduledSocialPost__TableStorage__PartitionKey` | No | `scheduled-social-post` | Partition key for scheduled post records. |

**Storage Configuration Note:**  
Either `ConnectionString` **or** `AccountEndpoint` must be set. **In production, you can reuse the same storage account connection string across LinkedIn token storage, blog promotion, and scheduled posts** — they use different table names, so no conflict occurs. For example, if you already have `LinkedIn__TokenStorage__ConnectionString` configured, you can set:
```
ScheduledSocialPost__TableStorage__ConnectionString = (same value as LinkedIn__TokenStorage__ConnectionString)
```
- **Option A (Shared Connection String):** Set `ScheduledSocialPost__TableStorage__ConnectionString` to your Azure Storage account connection string (simplest for single-account deployments).
- **Option B (Managed Identity):** Set `ScheduledSocialPost__TableStorage__AccountEndpoint` and configure managed identity on your Azure resource.
- **Table Name Rule:** `ScheduledSocialPost__TableStorage__TableName` must be 3-63 chars, start with a letter, and contain letters/numbers only. Use lowercase values such as `scheduledsocialposts`.

### Tip of the Day

Tips are stored in Azure Table Storage and posted on-demand via `/api/social-posts/tips/post`. At least one storage option must be configured.

Imported table rows can use either API-created Pascal-case fields (`Category`, `Tip`, `MoreInfoUrl`, `LastPostedDate`) or upload-friendly camel-case fields (`category`, `tip`, `moreInfoUrl`/`url`, `lastPostedDate`). The Azure Table system `Timestamp` is ignored for repost eligibility; only the explicit `LastPostedDate`/`lastPostedDate` property controls whether a tip has been posted recently.

| Config Key | Aspire Parameter | Environment Variable | Required | Default | Description |
|---|---|---|---|---|---|
| `TipOfDay:RepostCooldownDays` | `tip-of-day-repost-cooldown-days` | `TipOfDay__RepostCooldownDays` | No | `180` | Minimum days before a previously posted tip can be selected again. |
| `TipOfDay:InventoryWarningThreshold` | `tip-of-day-inventory-warning-threshold` | `TipOfDay__InventoryWarningThreshold` | No | `7` | Warn at or below this many eligible tips per active category. Use 0 for empty categories only or -1 to disable. |
| `TipOfDay:TableStorage:ConnectionString` | — | `TipOfDay__TableStorage__ConnectionString` | No* | — | Azure Table Storage connection string. Hardcoded to Azurite in AppHost. |
| `TipOfDay:TableStorage:AccountEndpoint` | — | `TipOfDay__TableStorage__AccountEndpoint` | No* | — | Azure Table Storage account endpoint. Use with managed identity. |
| `TipOfDay:TableStorage:TableName` | `tip-of-day-table-storage-table-name` | `TipOfDay__TableStorage__TableName` | No | `tipofthedaytips` | Table name for tip records. |
| `TipOfDay:TableStorage:PartitionKey` | `tip-of-day-table-storage-partition-key` | `TipOfDay__TableStorage__PartitionKey` | No | `tip-of-the-day` | Partition key for tip records. |

Either `ConnectionString` **or** `AccountEndpoint` must be set. The table name must be 3-63 characters, start with a letter, and contain letters/numbers only.

### NASA APOD

Uses the [NASA Science APOD API](https://github.com/nasa/apod-api). No NASA API key is required; the AppHost no longer requires the nasa-apod-api-key parameter. Existing stored keys may be removed. Deployments overriding NasaApod:BaseUrl must use the new endpoint below.

The client requests a specific date using `/YYMMDD` (for example, `/260920` for September 20, 2026). Without a date it requests the latest available entry using `?per_page=1`. Collection responses are supported; the legacy `date` query parameter is no longer used.

| Config Key | Aspire Parameter | Environment Variable | Required | Default | Description |
|---|---|---|---|---|---|
| `NasaApod:BaseUrl` | — | — | No | `https://science.nasa.gov/wp-json/wp/v2/apod-basic` | NASA APOD API base URL. Not mapped in AppHost. |

### NASA GIBS

No API key required — NASA GIBS is publicly accessible.

| Config Key | Aspire Parameter | Environment Variable | Required | Default | Description |
|---|---|---|---|---|---|
| `NasaGibs:BaseUrl` | `gibs-base-url` | `NasaGibs__BaseUrl` | No | `https://wvs.earthdata.nasa.gov/api/v1/snapshot` | GIBS Worldview Snapshot API base URL. |
| `NasaGibs:DefaultLayer` | `gibs-default-layer` | `NasaGibs__DefaultLayer` | No | `VIIRS_NOAA21_CorrectedReflectance_TrueColor` | Default imagery layer. |
| `NasaGibs:BboxSouth` | `gibs-bbox-south` | `NasaGibs__BboxSouth` | No | `38.40` | Southern boundary (latitude). |
| `NasaGibs:BboxWest` | `gibs-bbox-west` | `NasaGibs__BboxWest` | No | `-84.82` | Western boundary (longitude). |
| `NasaGibs:BboxNorth` | `gibs-bbox-north` | `NasaGibs__BboxNorth` | No | `42.32` | Northern boundary (latitude). |
| `NasaGibs:BboxEast` | `gibs-bbox-east` | `NasaGibs__BboxEast` | No | `-80.52` | Eastern boundary (longitude). |
| `NasaGibs:ImageWidth` | `gibs-image-width` | `NasaGibs__ImageWidth` | No | `1024` | Snapshot image width in pixels. |
| `NasaGibs:ImageHeight` | `gibs-image-height` | `NasaGibs__ImageHeight` | No | `768` | Snapshot image height in pixels. |

### Email Notifications

The scheduler sends **at most one failure email per named job every four
hours**. The first failure after retries triggers an alert. For example,
if the YouTube feed triggers an alert at 1:15 AM, another failure of that
job can trigger an alert at 5:15 AM or later. The blog feed can still alert
immediately, even though both use `rss-promotion`.

Scheduled and manual runs share the window. It starts when SMTP accepts
the email. Skipped alerts and successful runs leave the expiry unchanged.
All job runs and delivery attempts are still recorded. Check
`GET /api/jobs/{name}/runs` and posting history for suppressed failures.
See [email rate limiting](docs/EMAIL_RATE_LIMITING.md) for storage details.

A job can report `Succeeded` with partial delivery. An automatic retry
that recovers all deliveries produces no delivery alert. The test
notification endpoint bypasses the limit.

Failure emails include an HTML view and a plain-text fallback. The HTML
view groups failures by posting history ID and separates retries from
requests that require you to verify the post is absent. Each retry shows
the API path and JSON body together. Use the
[test notification](#test-failure-notification-email) to preview the
layout without publishing a post.

#### Monitoring emails

With both the [scheduler](#job-scheduler-configuration) and email enabled,
the API checks LinkedIn, scheduler health and digest timing at startup
and every five minutes. It checks tip inventory at startup and hourly.
The checks use the existing email recipient and do not publish content.

- **Tip inventory** sends at most one warning per category every 24 hours
  when seven or fewer tips are eligible by default. The count includes
  unused tips and tips past the configured cooldown. Only enabled
  `tip-of-day` jobs are checked. Jobs sharing a category share the warning.
  To replenish a category, use [Add Tip of the Day](#post-apisocial-poststips--add-tip-of-the-day).
- **Job recovery** sends an email when a failed or partially successful
  job next completes successfully with no unresolved platform failures.
  Scheduled and manual runs both count. The message includes the run ID,
  completion time and previous failure count. It confirms that the job
  ran successfully, even if there was no new content. Check posting
  history for any older missed deliveries. Recovery notifications have
  a separate four-hour limit per job.
- **LinkedIn** sends a reminder when the stored authorization has at most
  seven days remaining and another in the last 24 hours. Only the most
  urgent window applies on startup. A later refresh token expiry counts
  when a refresh token is present. Missing and expired credentials skip
  advance reminders. Personal accounts with a valid HTTPS origin get the
  [Reconnect LinkedIn](#reconnect-linkedin) button.
- **Scheduler health** emails share the four-hour limit with failure emails
  for the same job. Heartbeat alerts have a separate four-hour limit.
  [Scheduler health](#scheduler-health) shows current issues even when
  email is disabled or a repeat alert is suppressed.
- **Daily activity** arrives on the first check at or after 8 AM Eastern
  by default. It covers yesterday from midnight to midnight in New York,
  including daylight-saving changes. It counts platform deliveries, failed
  attempts (even if later recovered), publishing retries, failed or aborted
  jobs and runs with retries. It includes up to 20 recent publishing
  attempts and 20 upcoming entries for the next 24 hours, combining pending
  one-off posts with each enabled job's next run. Previews include up to
  100 characters of post text.

The digest catches up later the same day after a restart. It does not send
a backlog for missed days. Each digest date and LinkedIn reminder window
uses a separate reservation in the existing email rate limit store. A
failed send releases the reservation for another check.

#### Retry from an email

For a personal account, a LinkedIn `AUTH_FAILED` alert includes one
**[Reconnect LinkedIn](#reconnect-linkedin)** button and a plain-text
link, even when no retry is available. Renew access first, then review
the failed delivery separately. Simulated alerts omit the reconnect link.

Choose **Review retry** for the failed platform. Check the preview of
the saved text, hashtags, images and alt text before confirming in the
browser. Thread previews show each part with its own images. If the
preview cannot load, check posting history before trying again.

This reuses the stored post and requires no API key. If delivery
was uncertain, check the account for the post and any thread segments
before checking the confirmation box. The result shows the new history
ID when a retry was attempted.

Keep the email private. Anyone with a retry link can view the post and confirm
that delivery for up to 24 hours. Opening it does not send a post.
Successful platforms, partial threads and unavailable snapshots have
no retry button. The manual
[history retry](#manual-retries-from-history) remains available for
eligible deliveries after a link expires.

Each alert lists failed platforms, error codes, the job and run IDs, and
the posting history ID for each final attempt. RSS runs can contain multiple
posts. Even one post can have different final history IDs per platform.
Each eligible group includes its history lookup, retry path and JSON body.
Use the API key from your own environment. The email excludes credentials,
original content, raw provider messages and private image storage paths.

Verify uncertain deliveries before confirming that they were never published.
For partial threads or missing snapshots, the alert explains why replay is
unavailable. If a history write failed, check the provider and job logs.
An email failure is logged and never causes another publish.

#### Configuration

| Config Key | Aspire Parameter | Environment Variable | Required | Default | Description |
|---|---|---|---|---|---|
| `Email:Enabled` | — | `Email__Enabled` | No | `false` | Enable alerts and monitoring emails. |
| `Email:DailyDigestHourEastern` | `email-daily-digest-hour-eastern` | `Email__DailyDigestHourEastern` | No | `8` | Eastern hour from 0 through 23. Use -1 to disable only the digest. |
| `Email:RetryBaseUrl` | `email-retry-base-url` | `Email__RetryBaseUrl` | No | `https://api.barretblake.com` | HTTPS API origin for retry links. Aspire uses `https://localhost:7108`. |
| `Email:SmtpHost` | — | `Email__SmtpHost` | Yes* | — | SMTP host. |
| `Email:SmtpPort` | — | `Email__SmtpPort` | No | `587` | SMTP port. |
| `Email:UseSsl` | — | `Email__UseSsl` | No | `true` | Use STARTTLS. |
| `Email:Username` | — | `Email__Username` | Yes* | — | SMTP username. |
| `Email:Password` | — | `Email__Password` | Yes* | — | SMTP password. |
| `Email:FromAddress` | — | `Email__FromAddress` | Yes* | — | Sender address. |
| `Email:FromName` | — | `Email__FromName` | Yes* | — | Sender name. |
| `Email:ToAddress` | — | `Email__ToAddress` | Yes* | — | Alert recipient. |

**\*Required only when `Email:Enabled` is `true`.**

#### Notification frequency

The four-hour limit applies per named job. There is no global daily cap.
Scheduled RSS and satellite jobs use the consolidated scheduler alert to
avoid duplicate messages from their individual posting services.

#### Gmail Configuration Example

```json
{
  "Email": {
    "Enabled": true,
    "SmtpHost": "smtp.gmail.com",
    "SmtpPort": 587,
    "UseSsl": true,
    "Username": "yourname@gmail.com",
    "Password": "your-app-password",
    "FromAddress": "yourname@gmail.com",
    "FromName": "BarretApi Notifications",
    "ToAddress": "admin@yourdomain.com"
  }
}
```

**Note:** For Gmail, you must enable 2-factor authentication and generate an app password at <https://myaccount.google.com/apppasswords>.

**Complete Documentation:** See [`docs/EMAIL_NOTIFICATIONS.md`](docs/EMAIL_NOTIFICATIONS.md) and [`docs/EMAIL_RATE_LIMITING.md`](docs/EMAIL_RATE_LIMITING.md) for detailed information on email notifications, rate limiting, troubleshooting, and production deployment.

## Deployment

Pushing to `main` triggers `.github/workflows/main_barretapi.yml`. You can also
start it manually with `workflow_dispatch`. The workflow builds the full
solution with the .NET 11 SDK and runs the xUnit v3 tests in Release mode
using Microsoft.Testing.Platform. A failing test prevents deployment.

The workflow deploys the framework-dependent API to the `barretapi` Azure Web
App in `generalapps`. It then checks the Linux runtime and switches it to
`dotnet|11` if needed. Changing the runtime restarts the app.

Azure authentication uses OIDC federated credentials through `azure/login@v3`.
The user-assigned managed identity `id-barretapi-deploy` has the **Website
Contributor** role on the Web App. GitHub stores the client, tenant, and
subscription IDs. Deployment requires no publish profile or password.

### Official releases

For a stable release, increase `VersionPrefix` in `Directory.Build.props`
and include matching release notes such as [v2.0.0](docs/v2.0.0.md) in
the same push to `main`. The first lines provide the announcement summary.
After production passes the commit health check, a separate job creates
the matching Git tag and publishes a stable GitHub Release at that commit.
The release job has repository write access. The deployment job keeps
read access. Ordinary pushes with an unchanged version and manual deploys
skip publication. A conflicting tag stops publication. Rerunning the
original workflow after success leaves the release intact.

The existing `github-release` scheduler can pick up a published release on
its next eligible check. The deployment workflow sends no social posts.

### Deployment health check

After deployment, GitHub Actions polls the App Service hostname over HTTPS.
The public `GET /health` endpoint returns the aggregate health status and the
build's Git commit. The workflow requires HTTP 200 and `Healthy <commit>`
for the exact revision it deployed. This checks that the API is responding
without making social posts or requiring an API key. It does not test storage
or external social platforms.

Each request has a ten-second timeout. The workflow waits ten seconds between
attempts and allows six minutes for startup. If the check still fails, it
restarts the Web App once and repeats the same check. A failed restart or a
second timeout fails the workflow. Inspect App Service startup logs with
`az webapp log startup show -g generalapps -n barretapi` to diagnose failures.

### Azure resources

| Resource | Name | Resource group | Notes |
|---|---|---|---|
| Web App | `barretapi` | `generalapps` | Linux, .NET 11, Always On, system-assigned managed identity |
| App Service plan | `as-generalapps` | `generalapps` | Basic B1, East US |
| Storage account | `stgeneralapps` | `generalapps` | All tables and blob containers. The Web App's managed identity has **Storage Table Data Contributor** and **Storage Blob Data Contributor**; settings ending in `AccountEndpoint` rely on those roles, settings ending in `ConnectionString` use the account key. |
| Deploy identity | `id-barretapi-deploy` | `generalapps` | Federated credential for `repo:barretb/BarretApi:ref:refs/heads/main` |

Production configuration is stored as App Service application settings on the Web App, not in the repository.

### Telemetry

Telemetry reaches Application Insights (`barretapi20261110848`) through the Azure Monitor OpenTelemetry exporter in `BarretApi.ServiceDefaults`. It is turned on whenever `APPLICATIONINSIGHTS_CONNECTION_STRING` is set, and that setting is configured on the Web App. Locally under Aspire, telemetry goes to the dashboard over OTLP instead.

Keep the App Service **codeless Application Insights agent** turned off (`ApplicationInsightsAgent_EXTENSION_VERSION=disabled`). When it was on, a platform restart on 2026-12-03 made every resilience-wrapped `HttpClient` call fail with `FileNotFoundException` for `Microsoft.Extensions.Http.Diagnostics`, even though the DLL was deployed. The agent also duplicates the telemetry the exporter already sends.

Build and deploy are a single job. They were split so the publish output could cross between two GitHub-hosted runners as an artifact; both halves now run on the same machine, so that upload/download round-trip was removed.

CI runs the full test suite before publishing, but running it locally before pushing catches failures sooner:

```bash
dotnet test --solution BarretApi.slnx -c Release
```

### Self-hosted runner

The workflow runs on a **self-hosted runner** registered to this repository, not on GitHub-hosted minutes. The runner is a Docker container defined in `C:\projects\RunBarretRun\compose.yaml` (service `barretapi-runner`), sharing the .NET SDK image used by the DungeonHostv4 runner. It is a separate container only because runners on a personal account are scoped to a single repository.

Start it (the first run needs a registration token; afterwards the registration persists in the `barretapi-runner-data` volume):

```powershell
$env:BARRETAPI_RUNNER_TOKEN = (gh api -X POST repos/barretb/BarretApi/actions/runners/registration-token --jq .token)
docker compose -f C:\projects\RunBarretRun\compose.yaml up -d --build barretapi-runner
```

Two consequences worth knowing:

- **Jobs only run while the container is up.** A push still queues a run, but it expires after about 24 hours if the machine is off — so a deploy can silently never happen. Check the Actions tab if a change does not appear in production.
- **The workspace persists between runs.** The publish step clears its output directory first, since `dotnet publish` writes over stale files rather than replacing the directory.

The container carries no Docker socket. If CI ever needs to run the Testcontainers-based integration tests, mount `/var/run/docker.sock` into the service the way the DungeonHostv4 runner does.
## Production Notes

### HTTPS Requirement

Always call production endpoints using `https://`. Using `http://` may result in redirect behavior where clients retry with the wrong method and receive `405 Method Not Allowed`.

### Scheduled Posts Configuration

Before deploying to production, ensure **at least one** of the following is configured:
- `ScheduledSocialPost__TableStorage__ConnectionString` — Can reuse your existing Azure Storage account (same as LinkedIn or Blog Promotion if using one storage account)
- `ScheduledSocialPost__TableStorage__AccountEndpoint` — Set to your table storage account endpoint and configure managed identity

**Unified Storage Pattern (Recommended):**  
If you have a single Azure Storage account for all features:
```bash
# Set the same connection string for all table storage features
export LinkedIn__TokenStorage__ConnectionString="DefaultEndpointsProtocol=..."
export BlogPromotion__TableStorage__ConnectionString="DefaultEndpointsProtocol=..."  # Same
export ScheduledSocialPost__TableStorage__ConnectionString="DefaultEndpointsProtocol=..."  # Same
```
Each feature uses its own table name (`linkedintokens`, `blogpostpromotions`, `scheduledsocialposts`), so there's no conflict.

**Error:** If neither `ConnectionString` nor `AccountEndpoint` is set, the API will fail at startup with `OptionsValidationException: ScheduledSocialPost:TableStorage:ConnectionString or AccountEndpoint must be configured.`

If scheduled-post requests fail with a table initialization error, verify `ScheduledSocialPost__TableStorage__TableName` is lowercase alphanumeric (example: `scheduledsocialposts`) and restart the app after updating app settings.

Some production environments restrict table creation at runtime. In that case, pre-create the scheduled-post table and grant the app identity table data-plane permissions before calling scheduled endpoints.

### Job Scheduler Configuration

`JobSchedulerOptions` is validated with `.ValidateOnStart()`, so this configuration is required **before deploying this build at all** — whether or not `JobScheduler:Enabled` is `true`. A missing value fails application startup, taking down the entire API, not just the scheduler. Ensure **at least one** of the following is configured:
- `JobScheduler__TableStorage__ConnectionString` — can reuse your existing Azure Storage account (same as LinkedIn, Blog Promotion, or Scheduled Posts if using one storage account).
- `JobScheduler__TableStorage__AccountEndpoint` — set to your table storage account endpoint and configure managed identity. This option is not wired to an AppHost parameter; set it directly as an Azure App Service application setting.

The scheduler uses two tables, both configurable and defaulting to lowercase names: `scheduledjobs` (`JobScheduler__TableStorage__JobsTableName`) for job definitions and `jobruns` (`JobScheduler__TableStorage__RunsTableName`) for run history.

**Unified Storage Pattern:** as with the other table-storage features, you can point `JobScheduler__TableStorage__ConnectionString` at the same storage account used everywhere else in this app — each feature uses its own table name, so there's no conflict.

**Always On:** the `barretapi` Web App must have **Always On** enabled before any job is turned on in production. Without it, App Service unloads the process when idle and the background tick loop stops — jobs simply stop firing, silently, until the next request happens to wake the app. This is a portal setting (Web App → Configuration → General settings), not something set in code or the AppHost.

The Power Automate flows this scheduler replaces are being retired incrementally; see [`docs/JOB_SCHEDULER.md`](docs/JOB_SCHEDULER.md#migrating-from-power-automate) for the migration sequence. Both triggers call the same services, so a flow and its equivalent job can coexist safely during cutover.

### LinkedIn Rollout Checklist

1. Add LinkedIn configuration values to deployment settings before enabling LinkedIn in client requests.
2. Complete the authenticated browser setup described under [LinkedIn OAuth](#get-apilinkedinauth--initiate-linkedin-oauth-flow), then authorize the application.
3. Retrieve your profile URN from `/api/linkedin/profile` and set `LinkedIn:AuthorUrn` to `urn:li:person:<sub>`.
4. Validate with a `linkedin`-only request first, then test mixed-platform requests.
5. Confirm mixed-platform failure handling returns `207` when LinkedIn fails and another platform succeeds.

### Security

- Use least-privilege LinkedIn app permissions.
- Rotate access tokens regularly.
- Never log or return token values in API responses.
- Store all secrets in Aspire AppHost User Secrets during development and in secure deployment configuration for production.
