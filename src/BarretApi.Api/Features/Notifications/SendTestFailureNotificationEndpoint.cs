using BarretApi.Core.Models;
using BarretApi.Core.Services;
using FastEndpoints;
using Microsoft.AspNetCore.Http.Features;

namespace BarretApi.Api.Features.Notifications;

public sealed record TestFailureNotificationResponse(bool Accepted, string Message);

public sealed class SendTestFailureNotificationEndpoint(TestFailureNotificationService service)
	: EndpointWithoutRequest<TestFailureNotificationResponse>
{
	private readonly TestFailureNotificationService _service = service;

	public override void Configure()
	{
		Post("/api/notifications/test-failure");
		Summary(s =>
		{
			s.Summary = "Send a simulated post failure email to the configured recipient";
			s.Description = "Takes no input. Uses sample retry instructions without publishing, running a job or writing history.";
			s.Responses[200] = "The SMTP server accepted the test message.";
			s.Responses[400] = "Remove the request body and query parameters.";
			s.Responses[401] = "Missing or invalid X-Api-Key.";
			s.Responses[502] = "The email sender could not confirm SMTP acceptance.";
			s.Responses[503] = "Email notifications are disabled.";
		});
	}

	public override async Task HandleAsync(CancellationToken ct)
	{
		if (HttpContext.Request.QueryString.HasValue || HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
		{
			await Send.ResponseAsync(new(false, "Send an empty POST without query parameters."), 400, ct);
			return;
		}

		var status = await _service.SendAsync(ct);
		var (code, message) = status switch
		{
			EmailDeliveryStatus.Accepted => (200, "The SMTP server accepted the test email."),
			EmailDeliveryStatus.Disabled => (503, "Email notifications are disabled."),
			_ => (502, "Could not confirm SMTP acceptance. Check the server logs.")
		};
		await Send.ResponseAsync(new(status == EmailDeliveryStatus.Accepted, message), code, ct);
	}
}
