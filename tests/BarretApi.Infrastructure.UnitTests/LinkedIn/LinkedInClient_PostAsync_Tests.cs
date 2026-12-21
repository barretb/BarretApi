using System.Net;
using System.Net.Http.Json;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using BarretApi.Infrastructure.LinkedIn;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;

namespace BarretApi.Infrastructure.UnitTests.LinkedIn;

public sealed class LinkedInClient_PostAsync_Tests
{
	[Theory]
	[InlineData(false, true, "", 0, "AUTH_FAILED")]
	[InlineData(true, true, "", 0, "AUTH_FAILED")]
	[InlineData(false, true, "revoked", 400, "AUTH_FAILED")]
	[InlineData(false, true, "temporary", 503, "PLATFORM_ERROR")]
	[InlineData(false, false, "", 401, "AUTH_FAILED")]
	[InlineData(true, false, "", 403, "AUTH_FAILED")]
	[InlineData(true, false, "", 503, "IMAGE_UPLOAD_FAILED")]
	public async Task DistinguishesAuthenticationErrors_GivenPostOrImageFailure(
		bool image, bool expired, string refreshToken, int status, string expected)
	{
		var store = Substitute.For<ILinkedInTokenStore>();
		store.GetTokensAsync(Arg.Any<CancellationToken>()).Returns(new LinkedInTokenRecord
		{
			AccessToken = "test-access",
			AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(expired ? -1 : 1),
			RefreshToken = refreshToken
		});
		var handler = new FailureHandler(status);
		using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.org") };
		var options = Options.Create(new LinkedInOptions { AuthorUrn = "urn:li:person:abc" });
		var provider = new LinkedInTokenProvider(http, options, store, NullLogger<LinkedInTokenProvider>.Instance);
		var client = new LinkedInClient(http, options, provider, NullLogger<LinkedInClient>.Instance);
		var service = new SocialPostService([client], new TextShorteningService(), new TextSplitterService(),
			Substitute.For<IImageDownloadService>(), Substitute.For<IImageResizer>(), new HashtagService(),
			NullLogger<SocialPostService>.Instance);
		var post = new SocialPost
		{
			Text = "test",
			Images = image ? [new ImageData { Content = [1], ContentType = "image/jpeg", AltText = "test" }] : []
		};

		var results = await service.PostAsync(post);

		results.ShouldHaveSingleItem().ErrorCode.ShouldBe(expected);
		handler.Calls.ShouldBe(status == 0 ? 0 : 1);
		await store.DidNotReceiveWithAnyArgs().SaveTokensAsync(default!, default);
	}

	private sealed class FailureHandler(int status) : HttpMessageHandler
	{
		private readonly int _status = status;
		public int Calls { get; private set; }

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Calls++;
			return Task.FromResult(new HttpResponseMessage((HttpStatusCode)_status)
			{
				Content = JsonContent.Create(new { message = "rejected" })
			});
		}
	}
}
