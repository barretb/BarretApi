using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using Microsoft.Extensions.Logging;

namespace BarretApi.Infrastructure.Services;

/// <summary>
/// Downloads images from URLs with Content-Type validation and configurable size limits.
/// </summary>
public sealed class ImageDownloadService(
	HttpClient httpClient,
	ILogger<ImageDownloadService> logger) : IImageDownloadService
{
	private readonly HttpClient _httpClient = httpClient;
	private readonly ILogger<ImageDownloadService> _logger = logger;

	private static readonly HashSet<string> AllowedContentTypes = new(StringComparer.OrdinalIgnoreCase)
	{
		"image/jpeg",
		"image/png",
		"image/gif",
		"image/webp"
	};

	public async Task<ImageData> DownloadAsync(
		ImageUrl image,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(image);
		ArgumentException.ThrowIfNullOrWhiteSpace(image.Url);
		ArgumentException.ThrowIfNullOrWhiteSpace(image.AltText);

		_logger.LogInformation("Downloading image from {Url}", image.Url);

		var uri = new Uri(image.Url);
		using var response = await _httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
		response.EnsureSuccessStatusCode();

		var contentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";

		if (!AllowedContentTypes.Contains(contentType))
		{
			throw new InvalidOperationException(
				$"Unsupported image content type '{contentType}'. Allowed: {string.Join(", ", AllowedContentTypes)}");
		}

		var contentLength = response.Content.Headers.ContentLength;

		if (contentLength > image.MaxDownloadBytes)
		{
			throw new InvalidOperationException(
				$"Image exceeds maximum size of {image.MaxDownloadBytes} bytes (reported: {contentLength} bytes)");
		}

		// Bound the transfer even if the server omits or understates Content-Length.
		try
		{
			await response.Content.LoadIntoBufferAsync(image.MaxDownloadBytes, cancellationToken);
		}
		catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
		{
			throw new InvalidOperationException(
				$"Image exceeds maximum size of {image.MaxDownloadBytes} bytes.", ex);
		}

		var imageBytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
		var fileName = ExtractFileName(uri, contentType);

		_logger.LogInformation(
			"Downloaded image: {FileName} ({ContentType}, {Size} bytes)",
			fileName,
			contentType,
			imageBytes.Length);

		return new ImageData
		{
			Content = imageBytes,
			ContentType = contentType,
			AltText = image.AltText,
			FileName = fileName
		};
	}

	private static string ExtractFileName(Uri uri, string contentType)
	{
		var path = Uri.UnescapeDataString(uri.AbsolutePath);
		var lastSlash = path.LastIndexOf('/');

		if (lastSlash >= 0 && lastSlash < path.Length - 1)
		{
			return path[(lastSlash + 1)..];
		}

		var extension = contentType switch
		{
			"image/jpeg" => ".jpg",
			"image/png" => ".png",
			"image/gif" => ".gif",
			"image/webp" => ".webp",
			_ => ".bin"
		};

		return $"image{extension}";
	}
}
