namespace BarretApi.Core.Models;

public sealed record SocialPost
{
	public PublishingTemplate? Template { get; init; }
	public TemplateFields? Fields { get; init; }
	internal string? PublicationId { get; init; }
	public string Source { get; init; } = "post";
	public required string Text { get; init; }
	public DateTimeOffset? ScheduledForUtc { get; init; }
	public string? ScheduledPostId { get; init; }
	public IReadOnlyList<string> Hashtags { get; init; } = [];
	public IReadOnlyList<ImageData> Images { get; init; } = [];
	public IReadOnlyList<ImageUrl> ImageUrls { get; init; } = [];
	public IReadOnlyList<string> TargetPlatforms { get; init; } = [];
	public bool AutoThread { get; init; }
	internal string? TipId { get; init; }
	internal string? EntryIdentity { get; init; }
	internal string? PromotionRunId { get; init; }
}

/// <summary>
/// Represents an image to download from a URL before uploading to platforms.
/// </summary>
public sealed class ImageUrl
{
	public required string Url { get; init; }
	public required string AltText { get; init; }

	// Only application code can opt into a larger source image before per-platform resizing.
	[System.Text.Json.Serialization.JsonIgnore]
	public int MaxDownloadBytes { get; internal init; } = 1_048_576;

	// Only RSS posts supply a replacement for an unavailable hero image.
	internal Func<ImageData>? GenerateFallback { get; init; }
}
