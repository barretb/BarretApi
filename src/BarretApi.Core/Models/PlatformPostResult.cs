namespace BarretApi.Core.Models;

public sealed record PlatformPostResult
{
	public required string Platform { get; init; }
	public required bool Success { get; init; }
	internal bool ImageResized { get; init; }
	internal IReadOnlyList<string>? PreparedSegments { get; init; }
	internal IReadOnlyList<ImageData>? ResolvedImages { get; init; }
	public string? PostId { get; init; }
	public string? PostUrl { get; init; }
	public string? PublishedText { get; init; }
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<ImagePreview>? ImagePreviews { get; init; }
	public string? ErrorMessage { get; init; }
	public string? ErrorCode { get; init; }
	public Exception? Error { get; init; }

	/// <summary>
	/// Populated when a post was automatically split into a thread.
	/// Each element corresponds to one segment of the thread.
	/// </summary>
	public IReadOnlyList<PlatformPostResult>? ThreadResults { get; init; }
}
