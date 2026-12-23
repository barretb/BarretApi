using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using Microsoft.Extensions.Logging;

namespace BarretApi.Core.Services;

public sealed class SocialPostService(
	IEnumerable<ISocialPlatformClient> platformClients,
	ITextShorteningService textShorteningService,
	ITextSplitterService textSplitterService,
	IImageDownloadService imageDownloadService,
	IImageResizer imageResizer,
	IHashtagService hashtagService,
	ILogger<SocialPostService> logger,
	IScheduledSocialPostRepository? scheduledSocialPostRepository = null,
	IScheduledPostImageStore? scheduledPostImageStore = null,
	PostHistoryWriter? history = null)
{
	private readonly PostHistoryWriter? _history = history;
	private readonly IReadOnlyDictionary<string, ISocialPlatformClient> _clients =
		platformClients.ToDictionary(c => c.PlatformName, StringComparer.OrdinalIgnoreCase);
	private readonly ITextShorteningService _textShorteningService = textShorteningService;
	private readonly ITextSplitterService _textSplitterService = textSplitterService;
	private readonly IImageDownloadService _imageDownloadService = imageDownloadService;
	private readonly IImageResizer _imageResizer = imageResizer;
	private readonly IHashtagService _hashtagService = hashtagService;
	private readonly ILogger<SocialPostService> _logger = logger;
	private readonly IScheduledSocialPostRepository? _scheduledSocialPostRepository = scheduledSocialPostRepository;
	private readonly IScheduledPostImageStore? _scheduledPostImageStore = scheduledPostImageStore;

	public async Task<string> ScheduleAsync(
		SocialPost post,
		CancellationToken cancellationToken = default)
	{
		if (_scheduledSocialPostRepository is null)
		{
			throw new InvalidOperationException("Scheduled social post repository is not configured.");
		}

		if (!post.ScheduledForUtc.HasValue)
		{
			throw new InvalidOperationException("ScheduledForUtc is required when scheduling a post.");
		}

		var now = DateTimeOffset.UtcNow;
		var scheduledForUtc = post.ScheduledForUtc.Value.ToUniversalTime();
		if (scheduledForUtc <= now)
		{
			throw new InvalidOperationException("ScheduledForUtc must be in the future.");
		}

		var scheduledPostId = post.ScheduledPostId ?? Guid.NewGuid().ToString("N");

		var uploadedImages = new List<StoredImageData>();
		for (var i = 0; i < post.Images.Count; i++)
		{
			var image = post.Images[i];
			if (_scheduledPostImageStore is null)
			{
				throw new InvalidOperationException("Scheduled post image store is not configured but images were provided.");
			}

			var blobName = await _scheduledPostImageStore.UploadAsync(
				scheduledPostId, i, image.Content, image.ContentType, cancellationToken);
			uploadedImages.Add(new StoredImageData
			{
				BlobName = blobName,
				ContentType = image.ContentType,
				AltText = image.AltText,
				FileName = image.FileName
			});
		}

		var record = new ScheduledSocialPostRecord
		{
			ScheduledPostId = scheduledPostId,
			ScheduledForUtc = scheduledForUtc,
			Status = ScheduledPostStatus.Pending,
			Text = post.Text,
			Hashtags = post.Hashtags,
			TargetPlatforms = GetTargetPlatformNames(post.TargetPlatforms),
			AutoThread = post.AutoThread,
			DeliveryTrackingEnabled = true,
			ImageUrls = post.ImageUrls,
			UploadedImages = uploadedImages,
			CreatedAtUtc = now,
			LastAttemptedAtUtc = null,
			PublishedAtUtc = null,
			LastErrorCode = null,
			LastErrorMessage = null,
			AttemptCount = 0
		};

		await _scheduledSocialPostRepository.SaveScheduledAsync(record, cancellationToken);

		_logger.LogInformation(
			"Scheduled social post {ScheduledPostId} for {ScheduledForUtc}",
			scheduledPostId,
			scheduledForUtc);

		return scheduledPostId;
	}

	public async Task<IReadOnlyList<PlatformPostResult>> PreviewAsync(
		SocialPost post,
		CancellationToken cancellationToken = default)
	{
		var variants = Variants(post);
		var results = new List<PlatformPostResult>();
		foreach (var variant in variants)
		{
			results.AddRange(await PreviewVariantAsync(variant, cancellationToken));
		}
		return results;
	}

	private IReadOnlyList<SocialPost> Variants(SocialPost post)
	{
		var template = post.Template ?? PostingJobScope.Current?.Template;
		if (template is null)
		{
			return [post];
		}
		var targets = post.TargetPlatforms.Count > 0 ? post.TargetPlatforms : GetTargetPlatformNames([]);
		return targets.Distinct(StringComparer.OrdinalIgnoreCase).Select(p => template.Render(post, p)).ToList();
	}

	private async Task<IReadOnlyList<PlatformPostResult>> PreviewVariantAsync(SocialPost post, CancellationToken cancellationToken)
	{
		var plan = PreparePublication(post);
		string? downloadError = null;
		try
		{
			await ResolveImagesAsync(plan, cancellationToken);
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			_logger.LogWarning(ex, "Could not download an image for preview");
			var index = plan.Images.Count - post.Images.Count;
			var limit = post.ImageUrls[index].MaxDownloadBytes;
			downloadError = $"Could not download image {index + 1}. Check the URL, format and {limit} byte download limit.";
		}

		var previews = await Task.WhenAll(plan.Targets.Select(t => PreviewTargetAsync(plan, t.Client, downloadError, cancellationToken)));
		var unavailable = post.TargetPlatforms.Except(_clients.Keys, StringComparer.OrdinalIgnoreCase);
		return [.. previews, .. unavailable.Select(name => new PlatformPostResult
		{
			Platform = name, Success = false, ErrorCode = "PLATFORM_NOT_CONFIGURED",
			ErrorMessage = "This platform is not configured."
		})];
	}

	private async Task<PlatformPostResult> PreviewTargetAsync(Publication plan, ISocialPlatformClient client,
		string? downloadError, CancellationToken ct)
	{
		var result = new PlatformPostResult { Platform = client.PlatformName, Success = false };
		try
		{
			var config = await client.GetConfigurationAsync(ct);
			var segments = PrepareText(plan.Text, plan.Post.AutoThread, config.MaxCharacters);
			result = result with
			{
				PublishedText = segments[0],
				ThreadResults = segments.Count > 1
					? segments.Select(text => new PlatformPostResult { Platform = client.PlatformName, Success = true, PublishedText = text }).ToList()
					: null
			};
			if (downloadError is not null)
			{
				return result with { ErrorCode = "IMAGE_DOWNLOAD_FAILED", ErrorMessage = downloadError };
			}
			if (plan.Images.Count > config.MaxImages)
			{
				return result with { ErrorCode = "VALIDATION_FAILED", ErrorMessage = $"This platform accepts up to {config.MaxImages} images." };
			}
			if (plan.Images.Any(i => i.AltText.Length > config.MaxAltTextLength))
			{
				return result with { ErrorCode = "VALIDATION_FAILED", ErrorMessage = $"Alt text exceeds {config.MaxAltTextLength} characters." };
			}
			var previews = plan.Images.Select(image => PreviewImage(image, config)).ToArray();
			return result with { Success = true, ImagePreviews = previews };
		}
		catch (Exception ex) when (!ct.IsCancellationRequested)
		{
			_logger.LogWarning(ex, "Could not preview post for {Platform}", client.PlatformName);
			return result.PublishedText is null
				? result with { ErrorCode = "CONFIGURATION_FAILED", ErrorMessage = "Could not prepare the platform preview." }
				: result with { ErrorCode = "IMAGE_PREPARATION_FAILED", ErrorMessage = "An image could not be decoded or resized to the platform limits." };
		}
	}

	private ImagePreview PreviewImage(ImageData image, PlatformConfiguration config)
	{
		var prepared = PrepareImageForPlatform(image, config);
		var (width, height) = _imageResizer.GetDimensions(prepared.Content);
		var thumbnail = _imageResizer.ResizeToFit(prepared.Content, 128 * 1024, 230_400);
		return new ImagePreview(image.AltText, image.ContentType, image.Content.Length, prepared.ContentType,
			prepared.Content.Length, width, height, !ReferenceEquals(image, prepared), config.MaxImageSizeBytes,
			config.MaxImagePixels, thumbnail);
	}

	public async Task<IReadOnlyList<ThreadPostingResult>> PostThreadAsync(
		SocialThread thread,
		CancellationToken cancellationToken = default)
	{
		var started = DateTimeOffset.UtcNow;
		var correlationId = Guid.NewGuid().ToString("N");
		using var scope = _logger.BeginScope(new Dictionary<string, object>
		{
			["CorrelationId"] = correlationId
		});

		var targetPlatforms = ResolveTargetPlatforms(thread.TargetPlatforms);

		_logger.LogInformation(
			"Posting thread ({SegmentCount} segments) to {PlatformCount} platform(s): {Platforms}",
			thread.Segments.Count,
			targetPlatforms.Count,
			string.Join(", ", targetPlatforms.Select(c => c.PlatformName)));

		var tasks = targetPlatforms.Select(client =>
			PostThreadToPlatformAsync(client, thread, cancellationToken));

		var results = await Task.WhenAll(tasks);
		if (_history is not null)
		{
			await _history.RecordThreadAsync(thread, results, started);
		}

		return results;
	}

	private async Task<ThreadPostingResult> PostThreadToPlatformAsync(
		ISocialPlatformClient client,
		SocialThread thread,
		CancellationToken cancellationToken,
		bool preparedText = false)
	{
		var preparedThread = new List<ThreadPost>();
		try
		{
			var config = await client.GetConfigurationAsync(cancellationToken);
			var segmentPosts = new List<ThreadSegmentPost>();

			foreach (var segment in thread.Segments)
			{
				var shortenedText = preparedText ? segment.Text : _textShorteningService.Shorten(
					_hashtagService.ProcessHashtags(segment.Text, segment.Hashtags).FinalText, config.MaxCharacters);

				var allImages = new List<ImageData>(segment.Images);
				foreach (var imageUrl in segment.ImageUrls)
				{
					var imageData = await _imageDownloadService.DownloadAsync(imageUrl, cancellationToken);
					allImages.Add(imageData);
				}

				preparedThread.Add(new ThreadPost { Text = shortenedText, Images = allImages });
				var uploadedImages = new List<UploadedImage>();
				foreach (var imageData in allImages)
				{
					var prepared = PrepareImageForPlatform(imageData, config);
					var uploaded = await client.UploadImageAsync(prepared, cancellationToken);
					uploadedImages.Add(uploaded);
				}

				segmentPosts.Add(new ThreadSegmentPost
				{
					Text = shortenedText,
					Images = uploadedImages
				});
			}

			var segmentResults = await client.PostThreadAsync(segmentPosts, cancellationToken);
			var allSucceeded = segmentResults.All(r => r.Success);

			_logger.LogInformation(
				"Thread posted to {Platform}: {SuccessCount}/{TotalCount} segment(s) succeeded",
				client.PlatformName,
				segmentResults.Count(r => r.Success),
				segmentResults.Count);

			return new ThreadPostingResult
			{
				Platform = client.PlatformName,
				Success = allSucceeded,
				PreparedThread = preparedThread,
				SegmentResults = segmentResults
			};
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Unexpected error posting thread to {Platform}", client.PlatformName);
			return new ThreadPostingResult
			{
				Platform = client.PlatformName,
				Success = false,
				ErrorMessage = ex.Message,
				PreparedThread = preparedThread.Count == thread.Segments.Count ? preparedThread : null,
				ErrorCode = ex is PlatformAuthenticationException ? "AUTH_FAILED" : "UNKNOWN_ERROR"
			};
		}
	}

	public Task<IReadOnlyList<PlatformPostResult>> PostAsync(
		SocialPost post,
		CancellationToken cancellationToken = default)
	{
		return PostWithFailuresAsync(post, null, cancellationToken);
	}

	internal async Task<IReadOnlyList<PlatformPostResult>> PostWithFailuresAsync(
		SocialPost post, AutomatedPostFailures? directFailures, CancellationToken cancellationToken)
	{
		var job = PostingJobScope.Current;
		if (job is not null)
		{
			await job.BeginPublishingAsync(cancellationToken);
		}

		var publicationId = Guid.NewGuid().ToString("N");
		using var scope = _logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = publicationId });
		var final = new List<PlatformPostResult>();
		foreach (var variant in Variants(post))
		{
			final.AddRange(await PublishVariantAsync(variant with { PublicationId = publicationId }, directFailures, cancellationToken));
		}
		if (job is not null)
		{
			await job.FinishAsync(final.Any(r => r.Success || AutomatedDeliveryPolicy.RequiresReview(r)));
		}
		return final;
	}

	private async Task<IReadOnlyList<PlatformPostResult>> PublishVariantAsync(SocialPost post, AutomatedPostFailures? directFailures,
		CancellationToken cancellationToken)
	{
		var job = PostingJobScope.Current;
		var publicationId = post.PublicationId!;
		var plan = PreparePublication(post);
		var pending = plan.Targets;
		var attempt = job?.Details.Attempt ?? 1;
		var unavailable = job is null ? [] : post.TargetPlatforms
			.Except(pending.Select(t => t.Client.PlatformName), StringComparer.OrdinalIgnoreCase)
			.Select(name => new PlatformPostResult { Platform = name, Success = false, ErrorCode = "PLATFORM_NOT_CONFIGURED" })
			.ToList();

		while (true)
		{
			if (job is not null)
			{
				cancellationToken.ThrowIfCancellationRequested();
			}
			var started = DateTimeOffset.UtcNow;
			var results = await PublishBatchAsync(plan, pending, cancellationToken);
			for (var i = 0; i < pending.Count; i++)
			{
				pending[i].Result = results[i];
			}

			if (attempt == job?.Details.Attempt && unavailable.Count > 0)
			{
				results = [.. results, .. unavailable];
			}

			// The next batch determines which failures are final for both history and email.
			pending = job is not null && attempt < job.MaxAttempts
				? pending.Where(t => AutomatedDeliveryPolicy.CanRetry(t.Result!)).ToList() : [];
			var retrying = pending.Select(t => t.Client.PlatformName).ToArray();
			PostHistoryDetails? entry = null;
			if (_history is not null)
			{
				var details = job is null ? null : job.Details with { Attempt = attempt, PublicationId = publicationId };
				entry = await _history.RecordAsync(post, results, started, details, retrying, plan.Images);
			}

			(job?.Failures ?? directFailures)?.RecordBatch(post.Source, attempt, results, retrying, entry);
			if (job is null || pending.Count == 0)
			{
				break;
			}

			_logger.LogInformation("Retrying publication {PublicationId} on {Platforms} only",
				publicationId, string.Join(", ", retrying));
			await job.WaitForRetryAsync(attempt, cancellationToken);
			attempt++;
		}

		return [.. plan.Targets.Select(t => t.Result!), .. unavailable];
	}

	// One-off scheduled posts have their own durable receipt and retry policy.
	internal async Task<IReadOnlyList<PlatformPostResult>> PublishAsync(SocialPost post, CancellationToken cancellationToken)
	{
		var plan = PreparePublication(post);
		return await PublishBatchAsync(plan, plan.Targets, cancellationToken);
	}

	internal async Task<IReadOnlyList<RetryPreviewSegment>> PreviewRetryAsync(string platform, PostHistoryDetails post,
		HistoryRetrySnapshot snapshot, CancellationToken ct)
	{
		if (snapshot.Threads.TryGetValue(platform, out var thread))
		{
			return thread.Select(s => new RetryPreviewSegment(s.Text, PreviewImages(s.Images, ct))).ToArray();
		}

		// Most snapshots already have the exact shortened text or numbered segments.
		if (!snapshot.Segments.TryGetValue(platform, out var segments))
		{
			var config = await _clients[platform].GetConfigurationAsync(ct);
			segments = PrepareText(RetryText(post), snapshot.AutoThread, config.MaxCharacters);
		}
		var images = PreviewImages(snapshot.ImagesFor(platform), ct);
		return segments.Select((text, i) => new RetryPreviewSegment(text, i == 0 ? images : [])).ToArray();
	}

	private IReadOnlyList<RetryPreviewImage> PreviewImages(IReadOnlyList<ImageData> images, CancellationToken ct)
	{
		var previews = new List<RetryPreviewImage>(images.Count);
		foreach (var image in images)
		{
			ct.ThrowIfCancellationRequested();
			var jpeg = _imageResizer.ResizeToFit(image.Content, 512 * 1024, 1_500_000);
			previews.Add(new RetryPreviewImage(jpeg, image.AltText));
		}
		return previews;
	}

	private string RetryText(PostHistoryDetails post)
	{
		return _hashtagService.ProcessHashtags(post.Text, post.Hashtags).FinalText;
	}

	internal async Task<PlatformPostResult> RetryPlatformAsync(string platform, PostHistoryDetails post,
		HistoryRetrySnapshot snapshot, CancellationToken ct)
	{
		var client = _clients[platform];
		if (snapshot.Threads.TryGetValue(platform, out var segments))
		{
			var thread = new SocialThread { Segments = segments };
			return PostHistoryWriter.ThreadResult(await PostThreadToPlatformAsync(client, thread, ct, preparedText: true));
		}

		var target = new DeliveryTarget(client) { Segments = snapshot.Segments.GetValueOrDefault(platform) };
		var text = target.Segments is null ? RetryText(post) : post.Text;
		return await PostToPlatformAsync(target, text, snapshot.ImagesFor(platform), snapshot.AutoThread, ct);
	}

	private sealed class DeliveryTarget(ISocialPlatformClient client)
	{
		public ISocialPlatformClient Client { get; } = client;
		public PlatformConfiguration? Configuration { get; set; }
		public IReadOnlyList<string>? Segments { get; set; }
		public PlatformPostResult? Result { get; set; }
	}

	private sealed record Publication(SocialPost Post, string Text, List<DeliveryTarget> Targets, List<ImageData> Images);

	private Publication PreparePublication(SocialPost post)
	{
		var targets = ResolveTargetPlatforms(post.TargetPlatforms).Select(client => new DeliveryTarget(client)).ToList();
		var text = _hashtagService.ProcessHashtags(post.Text, post.Hashtags).FinalText;
		return new Publication(post, text, targets, [.. post.Images]);
	}

	private async Task ResolveImagesAsync(Publication plan, CancellationToken ct)
	{
		// Reuse downloaded bytes across platform attempts.
		var downloaded = plan.Images.Count - plan.Post.Images.Count;
		foreach (var url in plan.Post.ImageUrls.Skip(downloaded))
		{
			plan.Images.Add(await ResolveImageAsync(url, ct));
		}
	}

	private async Task<ImageData> ResolveImageAsync(ImageUrl url, CancellationToken ct)
	{
		try
		{
			var image = await _imageDownloadService.DownloadAsync(url, ct);
			if (url.GenerateFallback is not null)
			{
				// Catch invalid image data before one platform can publish different media.
				_imageResizer.GetDimensions(image.Content);
			}
			return image;
		}
		catch (Exception ex) when (url.GenerateFallback is not null && !ct.IsCancellationRequested)
		{
			_logger.LogWarning("RSS hero image unavailable ({Reason}). Generating a social card.", ex.GetType().Name);
			return url.GenerateFallback();
		}
	}

	private async Task<IReadOnlyList<PlatformPostResult>> PublishBatchAsync(
		Publication plan, IReadOnlyList<DeliveryTarget> pending, CancellationToken ct)
	{
		try
		{
			await ResolveImagesAsync(plan, ct);
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Failed to download images for post");
			return pending.Select(target => new PlatformPostResult
			{
				Platform = target.Client.PlatformName,
				Success = false,
				ErrorMessage = $"Image download failed: {ex.Message}",
				ErrorCode = "IMAGE_DOWNLOAD_FAILED",
				Error = ex
			}).ToList();
		}

		return await Task.WhenAll(pending.Select(async target =>
		{
			var result = await PostToPlatformAsync(target, plan.Text, plan.Images, plan.Post.AutoThread, ct);
			return result.Success ? result : result with { PreparedSegments = target.Segments, ResolvedImages = plan.Images };
		}));
	}

	public IReadOnlyList<string> GetTargetPlatformNames(IReadOnlyList<string> requestedPlatforms)
	{
		return ResolveTargetPlatforms(requestedPlatforms).Select(client => client.PlatformName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
	}

	private IReadOnlyList<string> PrepareText(string text, bool autoThread, int limit)
	{
		if (autoThread && new System.Globalization.StringInfo(text).LengthInTextElements > limit)
		{
			return _textSplitterService.Split(text, limit);
		}

		return [_textShorteningService.Shorten(text, limit)];
	}

	private IReadOnlyList<ISocialPlatformClient> ResolveTargetPlatforms(
		IReadOnlyList<string> requestedPlatforms)
	{
		if (requestedPlatforms.Count == 0)
		{
			return _clients.Values.ToList();
		}

		var resolved = new List<ISocialPlatformClient>();

		foreach (var name in requestedPlatforms.Distinct(StringComparer.OrdinalIgnoreCase))
		{
			if (_clients.TryGetValue(name, out var client))
			{
				resolved.Add(client);
			}
			else
			{
				_logger.LogWarning("Requested platform '{Platform}' is not configured", name);
			}
		}

		return resolved;
	}

	private async Task<PlatformPostResult> PostToPlatformAsync(
		DeliveryTarget target,
		string originalText,
		IReadOnlyList<ImageData> images,
		bool autoThread,
		CancellationToken cancellationToken)
	{
		var client = target.Client;
		try
		{
			_logger.LogInformation("Posting to {Platform}", client.PlatformName);

			var config = target.Configuration ??= await client.GetConfigurationAsync(cancellationToken);

			var segments = target.Segments ??= PrepareText(originalText, autoThread, config.MaxCharacters);
			if (segments.Count > 1)
			{
				return await PostAsAutoThreadAsync(client, segments, images, config, cancellationToken);
			}

			var textToPost = segments[0];

			if (textToPost != originalText)
			{
				_logger.LogInformation(
					"Text shortened for {Platform} from {OriginalLength} to {ShortenedLength} grapheme clusters (limit: {Limit})",
					client.PlatformName,
					originalText.Length,
					textToPost.Length,
					config.MaxCharacters);
			}

			var uploadedImages = new List<UploadedImage>();
			var imageResized = false;

			try
			{
				foreach (var imageData in images)
				{
					var preparedImage = PrepareImageForPlatform(imageData, config);
					imageResized |= !ReferenceEquals(preparedImage, imageData);
					_logger.LogDebug(
						"Uploading image {FileName} ({ContentType}, {Size} bytes) to {Platform}",
						preparedImage.FileName,
						preparedImage.ContentType,
						preparedImage.Content.Length,
						client.PlatformName);
					var uploaded = await client.UploadImageAsync(preparedImage, cancellationToken);
					uploadedImages.Add(uploaded);
				}
			}
			catch (Exception ex)
			{
				_logger.LogError(ex, "Failed to upload image to {Platform}", client.PlatformName);
				return new PlatformPostResult
				{
					Platform = client.PlatformName,
					Success = false,
					ErrorMessage = $"Image upload failed: {ex.Message}",
					ErrorCode = ex is PlatformAuthenticationException ? "AUTH_FAILED" : "IMAGE_UPLOAD_FAILED",
					Error = ex
				};
			}

			var result = await client.PostAsync(textToPost, uploadedImages, cancellationToken);

			if (result.Success)
			{
				_logger.LogInformation(
					"Successfully posted to {Platform}: {PostId}",
					client.PlatformName,
					result.PostId);
			}
			else
			{
				_logger.LogWarning(
					"Failed to post to {Platform}: {ErrorCode} - {Error}",
					client.PlatformName,
					result.ErrorCode,
					result.ErrorMessage);
			}

			return result with { PublishedText = textToPost, ImageResized = imageResized };
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Unexpected error posting to {Platform}", client.PlatformName);

			return new PlatformPostResult
			{
				Platform = client.PlatformName,
				Success = false,
				ErrorMessage = ex.Message,
				ErrorCode = target.Configuration is null && PostingJobScope.Current is not null ? "CONFIGURATION_FAILED" : "UNKNOWN_ERROR",
				Error = ex
			};
		}
	}

	private async Task<PlatformPostResult> PostAsAutoThreadAsync(
		ISocialPlatformClient client,
		IReadOnlyList<string> segments,
		IReadOnlyList<ImageData> images,
		PlatformConfiguration config,
		CancellationToken cancellationToken)
	{
		_logger.LogInformation(
			"Auto-threading {SegmentCount} segments for {Platform} (limit: {Limit})",
			segments.Count,
			client.PlatformName,
			config.MaxCharacters);

		// Upload images (attached to the first segment only)
		var uploadedImages = new List<UploadedImage>();
		try
		{
			foreach (var imageData in images)
			{
				var prepared = PrepareImageForPlatform(imageData, config);
				var uploaded = await client.UploadImageAsync(prepared, cancellationToken);
				uploadedImages.Add(uploaded);
			}
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Failed to upload image to {Platform} during auto-thread", client.PlatformName);
			return new PlatformPostResult
			{
				Platform = client.PlatformName,
				Success = false,
				ErrorMessage = $"Image upload failed: {ex.Message}",
				ErrorCode = ex is PlatformAuthenticationException ? "AUTH_FAILED" : "IMAGE_UPLOAD_FAILED",
				Error = ex
			};
		}

		var segmentPosts = segments.Select((t, i) => new ThreadSegmentPost
		{
			Text = t,
			Images = i == 0 ? uploadedImages : []
		}).ToList();

		var threadResults = await client.PostThreadAsync(segmentPosts, cancellationToken);
		var allSucceeded = threadResults.All(r => r.Success);
		var root = threadResults.FirstOrDefault();

		_logger.LogInformation(
			"Auto-thread posted to {Platform}: {SuccessCount}/{TotalCount} segment(s) succeeded",
			client.PlatformName,
			threadResults.Count(r => r.Success),
			threadResults.Count);

		return new PlatformPostResult
		{
			Platform = client.PlatformName,
			Success = allSucceeded,
			PostId = root?.PostId,
			PostUrl = root?.PostUrl,
			PublishedText = root?.PublishedText,
			ErrorMessage = allSucceeded ? null : threadResults.FirstOrDefault(r => !r.Success)?.ErrorMessage,
			ErrorCode = allSucceeded ? null : threadResults.FirstOrDefault(r => !r.Success)?.ErrorCode,
			ThreadResults = threadResults
		};
	}

	private ImageData PrepareImageForPlatform(ImageData image, PlatformConfiguration config)
	{
		var resizedBytes = _imageResizer.ResizeToFit(image.Content, config.MaxImageSizeBytes, config.MaxImagePixels);

		if (ReferenceEquals(resizedBytes, image.Content))
		{
			return image;
		}

		_logger.LogInformation(
			"Image converted/resized from {OriginalSize} bytes ({OriginalType}) to {NewSize} bytes (image/jpeg)",
			image.Content.Length,
			image.ContentType,
			resizedBytes.Length);

		return new ImageData
		{
			Content = resizedBytes,
			ContentType = "image/jpeg",
			AltText = image.AltText,
			FileName = Path.ChangeExtension(image.FileName, ".jpg")
		};
	}
}
