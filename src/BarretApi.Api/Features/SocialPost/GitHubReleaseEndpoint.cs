using System.Net;
using System.Text.Json;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using FastEndpoints;
using FluentValidation;

namespace BarretApi.Api.Features.SocialPost;

public sealed class GitHubReleaseRequest
{
	public string Repository { get; set; } = "";
	public long? ReleaseId { get; set; }
	public bool DryRun { get; set; } = true;
	public bool IncludePrereleases { get; set; }
	public bool IncludeCard { get; set; } = true;
	public string? Template { get; set; }
	public string[] Platforms { get; set; } = [];

	internal GitHubReleaseCommand ToCommand()
	{
		return new GitHubReleaseCommand
		{
			Repository = Repository,
			ReleaseId = ReleaseId,
			DryRun = DryRun,
			IncludePrereleases = IncludePrereleases,
			IncludeCard = IncludeCard,
			Template = Template,
			Platforms = Platforms
		};
	}
}

public sealed class GitHubReleaseValidator : Validator<GitHubReleaseRequest>
{
	public GitHubReleaseValidator()
	{
		RuleFor(r => r).Custom((request, context) =>
		{
			if (request.ToCommand().Validate(scheduled: false) is { } message)
			{
				context.AddFailure(message);
			}
		});
	}
}

public sealed record GitHubReleaseResponse(string Status, bool DryRun, string Repository, long? ReleaseId,
	string? Tag, string? Name, string? Url, DateTimeOffset? PublishedAtUtc, bool? Prerelease, string? Text,
	IReadOnlyList<PlatformResult> Results);

public sealed class GitHubReleaseEndpoint(GitHubReleaseService service) : Endpoint<GitHubReleaseRequest, GitHubReleaseResponse>
{
	private readonly GitHubReleaseService _service = service;

	public override void Configure()
	{
		Post("/api/social-posts/github-release");
		Summary(s =>
		{
			s.Summary = "Preview or announce a public GitHub release";
			s.Description = "Defaults to preview. Publishing requires dryRun=false and the releaseId from the preview.";
			s.Responses[409] = "This release was already claimed. Check posting history before retrying.";
			s.Responses[207] = "Some platforms failed.";
		});
	}

	public override async Task HandleAsync(GitHubReleaseRequest req, CancellationToken ct)
	{
		GitHubReleaseResult result;
		try
		{
			result = await _service.AnnounceAsync(req.ToCommand(), null, ct);
		}
		catch (GitHubRepositoryMismatchException ex)
		{
			AddError(ex.Message);
			await Send.ErrorsAsync(422, ct);
			return;
		}
		catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
		{
			AddError("Public GitHub repository not found.");
			await Send.ErrorsAsync(404, ct);
			return;
		}
		catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden)
		{
			AddError("GitHub refused the release request. Check access or retry after the rate limit resets.");
			await Send.ErrorsAsync(ex.StatusCode == HttpStatusCode.TooManyRequests ? 429 : 403, ct);
			return;
		}
		catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or JsonException
			|| (ex is OperationCanceledException && !ct.IsCancellationRequested))
		{
			AddError("Could not retrieve GitHub releases.");
			await Send.ErrorsAsync(502, ct);
			return;
		}

		var code = result.Status switch
		{
			"NoRelease" => 404,
			"AlreadyClaimed" => 409,
			"PlatformUnavailable" => 422,
			"Partial" => 207,
			"Failed" => 502,
			_ => 200
		};
		var release = result.Release;
		var platforms = CreateSocialPostEndpoint.BuildImmediateResponse(result.Results ?? [], req.DryRun).Results;
		await Send.ResponseAsync(new GitHubReleaseResponse(result.Status, req.DryRun, req.Repository,
			release?.Id, release?.Tag, release?.Name, release?.Url, release?.PublishedAtUtc, release?.Prerelease,
			result.Text, platforms), code, ct);
	}
}
