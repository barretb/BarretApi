namespace BarretApi.Core.Models;

public sealed record RetryHistoryCommand(string Id, IReadOnlyList<string> Platforms, bool ConfirmNotPublished);

public sealed record HistoryRetryResult(PostHistoryDetails? Post, string? Conflict = null);

public sealed record RetryPreviewSegment(string Text, IReadOnlyList<RetryPreviewImage> Images);

public sealed record RetryPreviewImage(byte[] Jpeg, string AltText);

// Private blob only. No provider credentials, raw errors or original download URLs.
internal sealed record HistoryRetrySnapshot
{
	public bool AutoThread { get; init; }
	public IReadOnlyList<ImageData> Images { get; init; } = [];
	public Dictionary<string, IReadOnlyList<ImageData>> ScheduledImages { get; init; } = [];
	public Dictionary<string, IReadOnlyList<string>> Segments { get; init; } = [];
	public Dictionary<string, IReadOnlyList<ThreadPost>> Threads { get; init; } = [];
	public string? EntryIdentity { get; init; }
	public string? PromotionRunId { get; init; }
	public string? TipId { get; init; }

	public IReadOnlyList<ImageData> ImagesFor(string platform)
	{
		return ScheduledImages.GetValueOrDefault(platform, Images);
	}
}
