namespace BarretApi.Api.Features.SocialPost;

public sealed class CreateSocialPostRequest
{
	public string? TemplateName { get; init; }
	public Core.Models.PublishingTemplate? Content { get; init; }
    public string? Text { get; init; }
    public DateTimeOffset? ScheduledFor { get; init; }
    public List<string>? Hashtags { get; init; }
    public List<string>? Platforms { get; init; }
    public List<ImageAttachmentRequest>? Images { get; init; }
    public SocialCardRequest? Card { get; init; }
    public bool DryRun { get; init; }
    public bool AutoThread { get; init; }
}

public sealed class ImageAttachmentRequest
{
    public required string Url { get; init; }
    public required string AltText { get; init; }
}
