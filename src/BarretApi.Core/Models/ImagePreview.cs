namespace BarretApi.Core.Models;

public sealed record ImagePreview(string AltText, string OriginalContentType, int OriginalBytes,
	string ContentType, int PreparedBytes, int Width, int Height, bool ConvertedOrResized,
	long MaxBytes, long? MaxPixels, byte[] ThumbnailJpeg);
