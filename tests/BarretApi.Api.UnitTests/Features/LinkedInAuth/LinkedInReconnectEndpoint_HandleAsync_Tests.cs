using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BarretApi.Api.Auth;
using BarretApi.Api.Features.LinkedInAuth;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Infrastructure.LinkedIn;
using FastEndpoints;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;

namespace BarretApi.Api.UnitTests.Features.LinkedInAuth;

[Collection<FastEndpointsCollection>]
public sealed class LinkedInReconnectEndpoint_HandleAsync_Tests : IAsyncDisposable
{
	private const string Origin = "https://api.example.org";
	private const string Route = "/api/linkedin/reconnect";
	private const string Callback = "/api/linkedin/auth/callback";
	private readonly ILinkedInTokenStore _store = Substitute.For<ILinkedInTokenStore>();
	private readonly LinkedInHandler _linkedIn = new();
	private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
	private readonly WebApplication _app;
	private readonly HttpClient _client;
	private readonly LinkedInTokenProvider _provider;

	public LinkedInReconnectEndpoint_HandleAsync_Tests()
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		builder.Services.AddSingleton(_store);
		builder.Services.AddMemoryCache();
		builder.Services.AddSingleton<TimeProvider>(_clock);
		builder.Services.AddSingleton<OAuthStateService>();
		builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new ApiKeyOptions { ApiKey = "test-key" }));
		builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new LinkedInOptions
		{
			ClientId = "app",
			ClientSecret = "test-secret",
			AuthorUrn = "urn:li:person:Owner"
		}));
		builder.Services.AddHttpClient("LinkedInOAuth", client => client.BaseAddress = new Uri("https://www.linkedin.com"))
			.ConfigurePrimaryHttpMessageHandler(() => _linkedIn);
		builder.Services.AddSingleton(sp => ActivatorUtilities.CreateInstance<LinkedInTokenProvider>(sp,
			sp.GetRequiredService<IHttpClientFactory>().CreateClient("LinkedInOAuth")));
		builder.Services.AddAuthentication(ApiKeyAuthHandler.SchemeName)
			.AddScheme<AuthenticationSchemeOptions, ApiKeyAuthHandler>(ApiKeyAuthHandler.SchemeName, null);
		builder.Services.AddAuthorization();
		builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
		builder.Services.AddRateLimiter(LinkedInReconnectEndpoint.ConfigureRateLimit);
		builder.Services.AddFastEndpoints(o =>
		{
			o.Assemblies = [typeof(LinkedInReconnectEndpoint).Assembly];
			o.Filter = t => t.Namespace == typeof(LinkedInReconnectEndpoint).Namespace;
		});
		_app = builder.Build();
		_app.UseCors();
		_app.UseRateLimiter();
		_app.UseAuthentication();
		_app.UseAuthorization();
		_app.UseFastEndpoints();
		_app.StartAsync().GetAwaiter().GetResult();
		_client = _app.GetTestClient();
		_client.BaseAddress = new Uri(Origin);
		_provider = _app.Services.GetRequiredService<LinkedInTokenProvider>();
		_store.GetTokensAsync(Arg.Any<CancellationToken>()).Returns(new LinkedInTokenRecord
		{
			AccessToken = "previous",
			RefreshToken = "",
			AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(1)
		});
	}

	[Fact]
	public async Task OnlyShowsForm_GivenLinkScanner()
	{
		using var page = await _client.GetAsync(Route);
		var html = await page.Content.ReadAsStringAsync();

		page.StatusCode.ShouldBe(HttpStatusCode.OK);
		page.Headers.CacheControl!.NoStore.ShouldBeTrue();
		page.Headers.Contains("Set-Cookie").ShouldBeFalse();
		page.Headers.GetValues("Content-Security-Policy").Single().ShouldContain("frame-ancestors 'none'");
		html.ShouldContain($"""<form method="post" action="{Route}">""");
		html.ShouldContain("Reconnect LinkedIn");
		html.ShouldNotContain("test-key");
		_store.ReceivedCalls().ShouldBeEmpty();
		_linkedIn.Calls.ShouldBe(0);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("https://another.example.org")]
	public async Task RejectsStart_GivenMissingOrCrossSiteOrigin(string? origin)
	{
		if (origin is not null)
		{
			_client.DefaultRequestHeaders.Add("Origin", origin);
		}

		using var response = await _client.PostAsync(Route, null);

		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		response.Headers.Contains("Set-Cookie").ShouldBeFalse();
		response.Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse();
	}

	[Fact]
	public async Task RejectsExcessStarts_GivenRepeatedRequests()
	{
		_client.DefaultRequestHeaders.Add("Origin", Origin);
		for (var attempt = 0; attempt < 10; attempt++)
		{
			using var response = await _client.PostAsync(Route, null);
			response.StatusCode.ShouldBe(HttpStatusCode.SeeOther);
		}

		using var limited = await _client.PostAsync(Route, null);

		limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
		limited.Headers.Contains("Set-Cookie").ShouldBeFalse();
	}

	[Fact]
	public async Task PreservesTokens_GivenRejectedAuthorizationCode()
	{
		_linkedIn.ExchangeStatus = HttpStatusCode.BadRequest;
		var callback = await StartAsync();

		using var response = await _client.GetAsync(callback);

		response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
		_linkedIn.Calls.ShouldBe(1);
		_store.ReceivedCalls().ShouldBeEmpty();
		(await response.Content.ReadAsStringAsync()).ShouldNotContain("new-access");
	}

	[Fact]
	public async Task ReplacesStoredAndCachedTokensOnce_GivenMatchingMember()
	{
		(await _provider.GetAccessTokenAsync()).ShouldBe("previous");
		var callback = await StartAsync();

		using var response = await _client.GetAsync(callback);
		using var replay = await _client.GetAsync(callback);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var html = await response.Content.ReadAsStringAsync();
		html.ShouldContain("LinkedIn reconnected");
		html.ShouldNotContain("new-access");
		_linkedIn.Bearer.ShouldBe("Bearer new-access");
		_linkedIn.Calls.ShouldBe(2);
		(await _provider.GetAccessTokenAsync()).ShouldBe("new-access");
		await _store.Received(1).SaveTokensAsync(Arg.Is<LinkedInTokenRecord>(r =>
			r.AccessToken == "new-access" && r.RefreshToken == "new-refresh"), Arg.Any<CancellationToken>());
		replay.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Theory]
	[InlineData("owner", 200, 403)]
	[InlineData(null, 200, 403)]
	[InlineData("Owner", 503, 502)]
	public async Task PreservesTokens_GivenUnverifiedProfile(string? sub, int userInfoStatus, int expected)
	{
		_linkedIn.Sub = sub;
		_linkedIn.UserInfoStatus = (HttpStatusCode)userInfoStatus;
		var callback = await StartAsync();

		using var response = await _client.GetAsync(callback + "&reconnect=false");

		((int)response.StatusCode).ShouldBe(expected);
		await _store.DidNotReceiveWithAnyArgs().SaveTokensAsync(default!, default);
		(await _provider.GetAccessTokenAsync()).ShouldBe("previous");
	}

	[Theory]
	[InlineData("denied")]
	[InlineData("expired")]
	[InlineData("no-cookie")]
	public async Task SkipsExchange_GivenIncompleteAuthorization(string scenario)
	{
		var callback = await StartAsync();
		switch (scenario)
		{
			case "denied": callback += "&error=access_denied"; break;
			case "expired": _clock.Advance(TimeSpan.FromMinutes(11)); break;
			case "no-cookie": _client.DefaultRequestHeaders.Remove("Cookie"); break;
		}

		using var response = await _client.GetAsync(callback);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		_linkedIn.Calls.ShouldBe(0);
		_store.ReceivedCalls().ShouldBeEmpty();
	}

	[Fact]
	public async Task RequiresApiKeyForInitialSetup_GivenEmptyStore()
	{
		_store.GetTokensAsync(Arg.Any<CancellationToken>()).Returns((LinkedInTokenRecord?)null);
		using var reconnect = await _client.GetAsync(await StartAsync());
		reconnect.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		await _store.DidNotReceiveWithAnyArgs().SaveTokensAsync(default!, default);

		using var anonymous = await _client.GetAsync("/api/linkedin/auth");
		anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		_client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
		using var setup = await _client.GetAsync("/api/linkedin/auth");
		var json = await setup.Content.ReadFromJsonAsync<JsonElement>();
		var url = new Uri(json.GetProperty("authUrl").GetString()!);
		_client.DefaultRequestHeaders.Remove("X-Api-Key");
		var callback = PrepareCallback(setup, url);

		using var response = await _client.GetAsync(callback);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
		await _store.ReceivedWithAnyArgs(1).SaveTokensAsync(default!, default);
	}

	private async Task<string> StartAsync()
	{
		using var start = new HttpRequestMessage(HttpMethod.Post, Route);
		start.Content = new FormUrlEncodedContent([]);
		start.Headers.Add("Origin", Origin);
		start.Headers.Add("Sec-Fetch-Site", "same-origin");
		using var response = await _client.SendAsync(start);
		response.StatusCode.ShouldBe(HttpStatusCode.SeeOther);
		return PrepareCallback(response, response.Headers.Location.ShouldNotBeNull());
	}

	private string PrepareCallback(HttpResponseMessage response, Uri url)
	{
		url.GetLeftPart(UriPartial.Path).ShouldBe("https://www.linkedin.com/oauth/v2/authorization");
		var query = QueryHelpers.ParseQuery(url.Query);
		query["redirect_uri"].ToString().ShouldBe(Origin + Callback);
		var cookie = response.Headers.GetValues("Set-Cookie").Single();
		_client.DefaultRequestHeaders.Remove("Cookie");
		_client.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
		return $"{Callback}?code=test-code&state={query["state"]}";
	}

	private sealed class LinkedInHandler : HttpMessageHandler
	{
		public int Calls { get; private set; }
		public string? Sub { get; set; } = "Owner";
		public HttpStatusCode UserInfoStatus { get; set; } = HttpStatusCode.OK;
		public HttpStatusCode ExchangeStatus { get; set; } = HttpStatusCode.OK;
		public string? Bearer { get; private set; }

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Calls++;
			if (request.RequestUri!.AbsoluteUri == "https://www.linkedin.com/oauth/v2/accessToken")
			{
				return Task.FromResult(new HttpResponseMessage(ExchangeStatus)
				{
					Content = JsonContent.Create(new { access_token = "new-access", refresh_token = "new-refresh", expires_in = 3600 })
				});
			}
			request.RequestUri.AbsoluteUri.ShouldBe("https://api.linkedin.com/v2/userinfo");
			Bearer = request.Headers.Authorization?.ToString();
			return Task.FromResult(new HttpResponseMessage(UserInfoStatus) { Content = JsonContent.Create(new { sub = Sub }) });
		}
	}

	public async ValueTask DisposeAsync()
	{
		_client.Dispose();
		await _app.DisposeAsync();
	}
}
