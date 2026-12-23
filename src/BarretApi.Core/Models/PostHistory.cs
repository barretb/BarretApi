namespace BarretApi.Core.Models;

public sealed record PostHistoryQuery
{
	public string? Kind { get; init; }
	public string? Source { get; init; }
	public string? Platform { get; init; }
	public string? Status { get; init; }
	public string? JobName { get; init; }
	public string? ScheduledPostId { get; init; }
	public DateTimeOffset? From { get; init; }
	public DateTimeOffset? To { get; init; }
	public int PageSize { get; init; } = 25;
	public string? ContinuationToken { get; init; }
}

public sealed record PostHistoryPage(IReadOnlyList<PostHistoryDetails> Posts, string? ContinuationToken);

public sealed record PostHistoryDetails
{
	public const string IdPattern = @"\A[0-9]{19}-[a-f0-9]{32}\z";

	public required string Id { get; init; }
	public required DateTimeOffset AttemptedAtUtc { get; init; }
	public required DateTimeOffset CompletedAtUtc { get; init; }
	public required string Kind { get; init; }
	public required string Source { get; init; }
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public string? ArchiveEntryIdentity { get; init; }
	public string? PublicationId { get; init; }
	public string? ArchiveUrl { get; init; }
	public required string Status { get; init; }
	public required string Text { get; init; }
	public required IReadOnlyList<string> Hashtags { get; init; }
	public int ImageCount { get; init; }
	public string? ScheduledPostId { get; init; }
	public DateTimeOffset? ScheduledForUtc { get; init; }
	public int? ScheduledAttempt { get; init; }
	public PostingJobDetails? Job { get; init; }
	public string? RetryOfId { get; init; }
	public IReadOnlyList<string>? RetryablePlatforms { get; init; }
	[System.Text.Json.Serialization.JsonIgnore]
	public string? RetryBlob { get; init; }
	[System.Text.Json.Serialization.JsonIgnore]
	public string? Version { get; init; }
	public required IReadOnlyList<PostDeliveryDetails> Results { get; init; }
}

public sealed record PostingJobDetails(string Name, string RunId, string Trigger, int Attempt)
{
	public string? PublicationId { get; init; }
}

public sealed record PostDeliveryDetails
{
	public required string Platform { get; init; }
	public required bool Success { get; init; }
	public string? PostId { get; init; }
	public string? PostUrl { get; init; }
	public string? PublishedText { get; init; }
	public string? ErrorCode { get; init; }
	public IReadOnlyList<PostDeliveryDetails>? Segments { get; init; }
}
