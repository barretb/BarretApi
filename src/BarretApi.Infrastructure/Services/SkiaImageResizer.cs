using BarretApi.Core.Interfaces;
using SkiaSharp;

namespace BarretApi.Infrastructure.Services;

/// <summary>
/// Resizes images using SkiaSharp with a quality-first strategy (85→45),
/// then dimension reduction as a fallback. Output is always JPEG.
/// </summary>
public sealed class SkiaImageResizer : IImageResizer
{
	private const long MaxDecodePixels = 64_000_000;
	private static readonly int[] QualitySteps = [85, 75, 65, 55, 45];

	public (int Width, int Height) GetDimensions(byte[] imageBytes)
	{
		using var codec = SKCodec.Create(new MemoryStream(imageBytes))
			?? throw new InvalidOperationException("Failed to read image dimensions.");
		return (codec.Info.Width, codec.Info.Height);
	}

	public byte[] ResizeToFit(byte[] imageBytes, long maxBytes, long? maxPixels = null)
	{
		ArgumentNullException.ThrowIfNull(imageBytes);

		if (imageBytes.Length == 0)
		{
			throw new ArgumentException("Image bytes cannot be empty.", nameof(imageBytes));
		}

		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

		using var codec = SKCodec.Create(new MemoryStream(imageBytes))
			?? throw new InvalidOperationException("Failed to read image dimensions.");
		var pixels = (long)codec.Info.Width * codec.Info.Height;
		var pixelLimit = maxPixels is > 0 ? maxPixels.Value : long.MaxValue;
		if (imageBytes.Length <= maxBytes && pixels <= pixelLimit && codec.EncodedFormat == SKEncodedImageFormat.Jpeg)
		{
			return imageBytes;
		}

		using var original = Decode(codec, pixels, pixelLimit);
		var decodedPixels = (long)original.Width * original.Height;
		if (decodedPixels <= pixelLimit && TryEncode(original, maxBytes) is { } encoded)
		{
			return encoded;
		}

		return ResizeAndEncode(original, maxBytes, pixelLimit);
	}

	private static SKBitmap Decode(SKCodec codec, long pixels, long pixelLimit)
	{
		// Decode large JPEGs at a smaller native resolution before allocating a full bitmap.
		var scale = Math.Min(1, Math.Sqrt((double)Math.Min(pixelLimit, MaxDecodePixels) / pixels));
		var size = codec.GetScaledDimensions((float)scale);
		if ((long)size.Width * size.Height > MaxDecodePixels)
		{
			throw new InvalidOperationException("Image is too large to decode safely.");
		}

		return SKBitmap.Decode(codec, new SKImageInfo(size.Width, size.Height))
			?? throw new InvalidOperationException("Failed to decode image.");
	}

	private static byte[] ResizeAndEncode(SKBitmap original, long maxBytes, long pixelLimit)
	{
		// Some codecs round to a supported scale or only decode at full size.
		var decodedPixels = (long)original.Width * original.Height;
		var initialScale = Math.Min(0.9, Math.Sqrt((double)pixelLimit / decodedPixels));
		for (var step = 9; step >= 1; step--)
		{
			var scale = initialScale * step / 9;
			var newWidth = Math.Max(1, (int)(original.Width * scale));
			var newHeight = Math.Max(1, (int)(original.Height * scale));
			var info = new SKImageInfo(newWidth, newHeight);

			using var resized = original.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
			if (resized is null)
			{
				break;
			}

			if ((long)newWidth * newHeight <= pixelLimit && TryEncode(resized, maxBytes) is { } result)
			{
				return result;
			}
		}

		throw new InvalidOperationException(
			$"Cannot resize image to fit within {maxBytes} bytes.");
	}

	private static byte[]? TryEncode(SKBitmap bitmap, long maxBytes)
	{
		using var image = SKImage.FromBitmap(bitmap);
		foreach (var quality in QualitySteps)
		{
			using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
			if (data.Size <= maxBytes)
			{
				return data.ToArray();
			}
		}

		return null;
	}
}
