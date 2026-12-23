using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using FastEndpoints;

namespace BarretApi.Api.Features.SocialPost;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class SourcePostRequest
{
	public string[] Repositories { get; init; } = [];
	public string[] Platforms { get; init; } = [];
	public bool DryRun { get; init; } = true;
	public string? Key { get; init; }
}

public sealed record SourcePostResponse(string Status, bool DryRun, string? Key, string? Text, IReadOnlyList<PlatformResult> Results);

public sealed class SourcePostEndpoint(SourcePostService service) : Endpoint<SourcePostRequest, SourcePostResponse>
{
	private readonly SourcePostService _service = service;

	public override void Configure()
	{
		Post("/api/social-posts/github-roundup", "/api/social-posts/earth-observatory");
		Summary(s => s.Summary = "Preview or publish the previous GitHub week or latest NASA Earth Observatory image");
	}

	public override async Task HandleAsync(SourcePostRequest req, CancellationToken ct)
	{
		var source = HttpContext.Request.Path.Value!.TrimEnd('/').Split('/')[^1].ToLowerInvariant();
		var command = new SourcePostCommand { Repositories = req.Repositories, Platforms = req.Platforms, DryRun = req.DryRun };
		if (command.Validate(source) is { } error)
		{
			AddError(error);
		}
		if (!req.DryRun && string.IsNullOrWhiteSpace(req.Key))
		{
			AddError("Preview the item and supply its key to publish.");
		}
		if (ValidationFailed)
		{
			await Send.ErrorsAsync(400, ct);
			return;
		}

		SourcePostResult result;
		try
		{
			result = await _service.RunAsync(source, command, req.Key, ct);
		}
		catch (Exception ex) when (ex is InvalidDataException or GitHubRepositoryMismatchException or HttpRequestException or JsonException or XmlException
			|| (ex is OperationCanceledException && !ct.IsCancellationRequested))
		{
			AddError("Could not read the source. Check the public repository names or try again later.");
			await Send.ErrorsAsync(502, ct);
			return;
		}
		var code = result.Status switch
		{
			"PlatformUnavailable" => 422,
			"AlreadyClaimed" or "PreviewChanged" => 409,
			"Partial" => 207,
			"Failed" or "PreviewFailed" => 502,
			_ => 200
		};
		var platforms = CreateSocialPostEndpoint.BuildImmediateResponse(result.Results ?? [], req.DryRun).Results;
		await Send.ResponseAsync(new SourcePostResponse(result.Status, req.DryRun, result.Key, result.Text, platforms), code, ct);
	}
}
