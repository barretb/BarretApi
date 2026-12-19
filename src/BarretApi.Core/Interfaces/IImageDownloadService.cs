using BarretApi.Core.Models;

namespace BarretApi.Core.Interfaces;

/// <summary>
/// Service for downloading images from URLs and converting them to <see cref="ImageData"/>.
/// </summary>
public interface IImageDownloadService
{
	/// <summary>
	/// Downloads an image from the specified URL with Content-Type validation and size limits.
	/// </summary>
	/// <param name="image">The source URL, alt text, and download limit.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	/// <returns>The downloaded image as <see cref="ImageData"/>.</returns>
	Task<ImageData> DownloadAsync(
		ImageUrl image,
		CancellationToken cancellationToken = default);
}
