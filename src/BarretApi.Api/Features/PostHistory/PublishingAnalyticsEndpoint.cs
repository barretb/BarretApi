using BarretApi.Core.Services;
using FastEndpoints;

namespace BarretApi.Api.Features.PostHistory;

public sealed class PublishingAnalyticsRequest
{
	public int Days { get; init; } = 30;
}

public sealed class PublishingAnalyticsEndpoint(PublishingAnalytics analytics) : Endpoint<PublishingAnalyticsRequest, PublishingReport>
{
	private readonly PublishingAnalytics _analytics = analytics;

	public override void Configure()
	{
		Get("/api/monitoring/publishing");
		Summary(s => s.Summary = "Publishing volume, delivery attempts and reliability by platform, source and UTC day");
	}

	public override async Task HandleAsync(PublishingAnalyticsRequest req, CancellationToken ct)
	{
		if (req.Days is < 1 or > 365)
		{
			AddError("Specify between 1 and 365 days.");
			await Send.ErrorsAsync(400, ct);
			return;
		}
		await Send.OkAsync(await _analytics.ReadAsync(req.Days, ct), ct);
	}
}
