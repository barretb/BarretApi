using System.Net;
using System.Net.Http.Headers;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using BarretApi.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using SkiaSharp;

namespace BarretApi.Infrastructure.UnitTests.Nasa;

public sealed class ApodImage_PostAsync_Tests
{
	private const string SourceUrl = "https://assets.science.nasa.gov/example.jpg";
	private const string AltText = "Geminids over Nogales";
	private readonly ISocialPlatformClient _bluesky = CreatePlatform("bluesky", 1_048_576);
	private readonly ISocialPlatformClient _mastodon = CreatePlatform("mastodon", 16_777_216, 33_177_600);

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task FitsEachUploadIndependently_GivenLargeApod(bool sendLength)
	{
		using var bitmap = new SKBitmap(600, 400);
		bitmap.Erase(SKColors.MidnightBlue);
		using var image = SKImage.FromBitmap(bitmap);
		using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 90);
		var bytes = jpeg.ToArray();
		// Pad after the JPEG end marker to reproduce the reported size without a large fixture.
		Array.Resize(ref bytes, 5_206_691);
		using var http = CreateHttpClient(bytes, sendLength ? bytes.Length : null);

		var result = await CreateService(http).PostAsync(null, ["bluesky", "mastodon"]);

		result.PlatformResults.Count.ShouldBe(2);
		result.PlatformResults.ShouldAllBe(r => r.Success);
		result.ImageAttached.ShouldBeTrue();
		result.ImageResized.ShouldBeTrue();
		await _bluesky.Received(1).UploadImageAsync(
			Arg.Is<ImageData>(i => i != null && i.Content.Length <= 1_048_576 && i.AltText == AltText),
			Arg.Any<CancellationToken>());
		await _mastodon.Received(1).UploadImageAsync(
			Arg.Is<ImageData>(i => i != null && i.Content.Length == bytes.Length && i.AltText == AltText),
			Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task RejectsOversizedApodBeforeUpload_GivenExcessiveReportedSize()
	{
		using var http = CreateHttpClient([], 16_777_217);

		var result = await CreateService(http).PostAsync(null, ["bluesky", "mastodon"]);

		result.ImageAttached.ShouldBeFalse();
		result.ImageResized.ShouldBeFalse();
		result.PlatformResults.ShouldAllBe(r => !r.Success && r.ErrorCode == "IMAGE_DOWNLOAD_FAILED");
		await _bluesky.DidNotReceiveWithAnyArgs().UploadImageAsync(default!);
		await _mastodon.DidNotReceiveWithAnyArgs().UploadImageAsync(default!);
	}

	[Theory]
	[InlineData(null)]
	[InlineData(100)]
	[InlineData(1_048_577)]
	public async Task PreservesOrdinaryDownloadLimit_GivenMissingIncorrectOrAccurateLength(int? length)
	{
		using var http = CreateHttpClient(new byte[1_048_577], length);
		var service = new ImageDownloadService(http, NullLogger<ImageDownloadService>.Instance);

		var error = await Should.ThrowAsync<InvalidOperationException>(() =>
			service.DownloadAsync(new ImageUrl { Url = SourceUrl, AltText = AltText }));

		error.Message.ShouldContain("1048576");
	}

	private NasaApodPostService CreateService(HttpClient http)
	{
		var nasa = Substitute.For<INasaApodClient>();
		nasa.GetApodAsync(null, Arg.Any<CancellationToken>()).Returns(new ApodEntry
		{
			Date = new DateOnly(2026, 12, 17),
			Title = "Geminids",
			Url = SourceUrl,
			Explanation = AltText,
			MediaType = ApodMediaType.Image
		});
		var downloads = new ImageDownloadService(http, NullLogger<ImageDownloadService>.Instance);
		var resizer = new SkiaImageResizer();
		var social = new SocialPostService([_bluesky, _mastodon], new TextShorteningService(),
			new TextSplitterService(), downloads, resizer, new HashtagService(), NullLogger<SocialPostService>.Instance);
		return new NasaApodPostService(nasa, social, resizer, NullLogger<NasaApodPostService>.Instance);
	}

	private static ISocialPlatformClient CreatePlatform(string name, long maxBytes, long? maxPixels = null)
	{
		var client = Substitute.For<ISocialPlatformClient>();
		client.PlatformName.Returns(name);
		client.GetConfigurationAsync(Arg.Any<CancellationToken>()).Returns(new PlatformConfiguration
		{
			Name = name,
			MaxCharacters = 300,
			MaxImageSizeBytes = maxBytes,
			MaxImagePixels = maxPixels
		});
		client.UploadImageAsync(Arg.Any<ImageData>(), Arg.Any<CancellationToken>())
			.Returns(new UploadedImage { PlatformImageId = "1", AltText = AltText });
		client.PostAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<UploadedImage>>(), Arg.Any<CancellationToken>())
			.Returns(new PlatformPostResult { Platform = name, Success = true });
		return client;
	}

	private static HttpClient CreateHttpClient(byte[] bytes, int? length)
	{
		var content = new StreamContent(new MemoryStream(bytes));
		content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
		content.Headers.ContentLength = length;
		return new HttpClient(new ImageHandler(content));
	}

	private sealed class ImageHandler(HttpContent content) : HttpMessageHandler
	{
		private readonly HttpContent _content = content;

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = _content });
		}
	}
}
