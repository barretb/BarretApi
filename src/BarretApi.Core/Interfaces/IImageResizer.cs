namespace BarretApi.Core.Interfaces;

/// <summary>
/// Abstracts image resizing to fit within byte size limits.
/// </summary>
public interface IImageResizer
{
	(int Width, int Height) GetDimensions(byte[] imageBytes);

	/// <summary>
	/// Resizes an image to fit the platform's byte and optional total pixel limits.
	/// Returns the original JPEG bytes when both limits are met.
	/// Output is always JPEG format.
	/// </summary>
	byte[] ResizeToFit(byte[] imageBytes, long maxBytes, long? maxPixels = null);
}
