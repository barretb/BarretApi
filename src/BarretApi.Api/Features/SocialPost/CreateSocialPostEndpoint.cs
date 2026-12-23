using BarretApi.Core.Services;
using FastEndpoints;
using BarretApi.Core.Interfaces;
using SocialPostModel = BarretApi.Core.Models.SocialPost;

namespace BarretApi.Api.Features.SocialPost;

public sealed class CreateSocialPostEndpoint(SocialPostService postService, ISocialCardGenerator cards)
    : Endpoint<CreateSocialPostRequest, CreateSocialPostResponse>
{
    private readonly ISocialCardGenerator _cards = cards;
    private readonly SocialPostService _postService = postService;
    public override void Configure()
    {
        Post("/api/social-posts");

        Summary(s =>
        {
            s.Summary = "Create a social post (JSON)";
            s.Description = "Post or schedule text with image URLs or a generated card. Set dryRun to preview text and images by platform without publishing.";
            s.ExampleRequest = new CreateSocialPostRequest
            {
                Text = "Hello from BarretApi! #dotnet #aspire",
                Hashtags = ["webapi"],
                Platforms = ["linkedin", "bluesky", "mastodon"],
                ScheduledFor = DateTimeOffset.Parse("2026-03-03T12:00:00Z"),
                Images =
                [
                    new ImageAttachmentRequest
                    {
                        Url = "https://example.com/photo.jpg",
                        AltText = "A descriptive alt text for the image"
                    }
                ]
            };
            s.ResponseExamples[200] = new CreateSocialPostResponse
            {
                Results =
                [
                    new PlatformResult
                    {
                        Platform = "linkedin",
                        Success = true,
                        PostId = "urn:li:share:123456789",
                        PostUrl = "https://www.linkedin.com/feed/update/urn%3Ali%3Ashare%3A123456789",
                        ShortenedText = "Hello from BarretApi! #dotnet #aspire #webapi"
                    },
                    new PlatformResult
                    {
                        Platform = "bluesky",
                        Success = true,
                        PostId = "at://did:plc:abc123/app.bsky.feed.post/xyz789",
                        PostUrl = "https://bsky.app/profile/your-handle.bsky.social/post/xyz789",
                        ShortenedText = "Hello from BarretApi! #dotnet #aspire #webapi"
                    },
                    new PlatformResult
                    {
                        Platform = "mastodon",
                        Success = true,
                        PostId = "109876543210",
                        PostUrl = "https://mastodon.social/@you/109876543210",
                        ShortenedText = "Hello from BarretApi! #dotnet #aspire #webapi"
                    }
                ],
                PostedAt = DateTimeOffset.Parse("2026-03-01T12:00:00Z"),
                Scheduled = false
            };
            s.ResponseExamples[207] = new CreateSocialPostResponse
            {
                Results =
                [
                    new PlatformResult
                    {
                        Platform = "linkedin",
                        Success = false,
                        Error = "LinkedIn API rejected the content",
                        ErrorCode = "VALIDATION_FAILED"
                    },
                    new PlatformResult
                    {
                        Platform = "bluesky",
                        Success = true,
                        PostId = "at://did:plc:abc123/app.bsky.feed.post/xyz789",
                        PostUrl = "https://bsky.app/profile/your-handle.bsky.social/post/xyz789",
                        ShortenedText = "Hello from BarretApi! #dotnet #aspire #webapi"
                    },
                    new PlatformResult
                    {
                        Platform = "mastodon",
                        Success = false,
                        Error = "Authentication failed",
                        ErrorCode = "AUTH_FAILED"
                    }
                ],
                PostedAt = DateTimeOffset.Parse("2026-03-01T12:00:00Z"),
                Scheduled = false
            };
            s.ResponseExamples[502] = new CreateSocialPostResponse
            {
                Results =
                [
                    new PlatformResult
                    {
                        Platform = "linkedin",
                        Success = false,
                        Error = "Authentication failed",
                        ErrorCode = "AUTH_FAILED"
                    },
                    new PlatformResult
                    {
                        Platform = "bluesky",
                        Success = false,
                        Error = "Rate limit exceeded",
                        ErrorCode = "RATE_LIMITED"
                    },
                    new PlatformResult
                    {
                        Platform = "mastodon",
                        Success = false,
                        Error = "Service unavailable",
                        ErrorCode = "PLATFORM_ERROR"
                    }
                ],
                PostedAt = DateTimeOffset.Parse("2026-03-01T12:00:00Z"),
                Scheduled = false
            };
            s.Responses[200] = "All targeted platforms succeeded.";
            s.Responses[207] = "Partial success: at least one platform succeeded and at least one failed.";
            s.Responses[400] = "Request validation failed.";
            s.Responses[401] = "Missing or invalid X-Api-Key.";
            s.Responses[502] = "All targeted platforms failed.";
        });
    }

    public override async Task HandleAsync(CreateSocialPostRequest req, CancellationToken ct)
    {
		var template = req.Content;
		if (req.TemplateName is { } name)
		{
			var state = await Resolve<PublishingGate>().ReadAsync(ct);
			if (!state.Templates.TryGetValue(name, out template))
			{
				AddError("Publishing template not found.");
				await Send.ErrorsAsync(400, ct);
				return;
			}
		}
        var socialPost = MapToSocialPost(req) with { Template = template };

        if (req.DryRun)
        {
            var previewResults = await _postService.PreviewAsync(socialPost, ct);
            var previewResponse = BuildImmediateResponse(previewResults, dryRun: true);
            await Send.ResponseAsync(previewResponse, 200, ct);
            return;
        }

        if (socialPost.ScheduledForUtc.HasValue)
        {
            var scheduledPostId = await _postService.ScheduleAsync(socialPost, ct);
            var scheduledResponse = BuildScheduledResponse(
                socialPost.ScheduledForUtc.Value,
                scheduledPostId);
            await Send.ResponseAsync(scheduledResponse, 200, ct);
            return;
        }

        var results = await _postService.PostAsync(socialPost, ct);
        var response = BuildImmediateResponse(results);
        var statusCode = DetermineStatusCode(results);

        await Send.ResponseAsync(response, statusCode, ct);
    }

    private SocialPostModel MapToSocialPost(CreateSocialPostRequest req)
    {
        var card = req.Card is null ? null : _cards.Generate(req.Card.ToCommand(req.Text));
        return new SocialPostModel
        {
            Text = string.IsNullOrWhiteSpace(req.Text) ? card?.AltText ?? string.Empty : req.Text,
            Images = card is null ? [] : [card],
            ScheduledForUtc = req.ScheduledFor?.ToUniversalTime(),
            TargetPlatforms = req.Platforms ?? [],
            Hashtags = req.Hashtags ?? [],
            AutoThread = req.AutoThread,
            ImageUrls = req.Images?.Select(i => new Core.Models.ImageUrl
            {
                Url = i.Url,
                AltText = i.AltText
            }).ToList() ?? []
        };
    }

    internal static CreateSocialPostResponse BuildImmediateResponse(
        IReadOnlyList<Core.Models.PlatformPostResult> results,
        bool dryRun = false)
    {
        return new CreateSocialPostResponse
        {
            Results = results.Select(r => new PlatformResult
            {
                Platform = r.Platform,
                Success = r.Success,
                PostId = r.PostId,
                PostUrl = r.PostUrl,
                ShortenedText = r.PublishedText,
                ImagePreviews = r.ImagePreviews,
                Error = r.Success ? null : r.ErrorMessage,
                ErrorCode = r.Success ? null : r.ErrorCode,
                Threaded = r.ThreadResults is not null,
                ThreadedPosts = r.ThreadResults?.Select(t => new ThreadedPostResult
                {
                    Success = t.Success,
                    PostId = t.PostId,
                    PostUrl = t.PostUrl,
                    PublishedText = t.PublishedText,
                    Error = t.Success ? null : t.ErrorMessage,
                    ErrorCode = t.Success ? null : t.ErrorCode
                }).ToList()
            }).ToList(),
            PostedAt = dryRun ? null : DateTimeOffset.UtcNow,
            Scheduled = false,
            DryRun = dryRun
        };
    }

    private static CreateSocialPostResponse BuildScheduledResponse(
        DateTimeOffset scheduledFor,
        string scheduledPostId)
    {
        return new CreateSocialPostResponse
        {
            Results = [],
            PostedAt = null,
            Scheduled = true,
            ScheduledPostId = scheduledPostId,
            ScheduledFor = scheduledFor
        };
    }

    private static int DetermineStatusCode(IReadOnlyList<Core.Models.PlatformPostResult> results)
    {
        if (results.All(r => r.Success))
        {
            return 200;
        }

        if (results.Any(r => r.Success))
        {
            return 207;
        }

        return 502;
    }
}
