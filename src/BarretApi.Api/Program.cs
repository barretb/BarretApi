using BarretApi.Api.Auth;
using BarretApi.Api.Features.EmailRetry;
using BarretApi.Api.Features.LinkedInAuth;
using BarretApi.Api.Scheduling;
using BarretApi.Api.Validation;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services;
using BarretApi.Core.Services.Jobs;
using BarretApi.Infrastructure.Bluesky;
using BarretApi.Infrastructure.DiceBear;
using BarretApi.Infrastructure.GitHub;
using BarretApi.Infrastructure.LinkedIn;
using BarretApi.Infrastructure.Mastodon;
using BarretApi.Infrastructure.Nasa;
using BarretApi.Infrastructure.Services;
using FastEndpoints;
using FastEndpoints.Swagger;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddCors(options =>
{
	options.AddDefaultPolicy(policy =>
	{
		policy
			.AllowAnyOrigin()
			.AllowAnyMethod()
			.AllowAnyHeader();
	});
});

builder.Services.Configure<BlueskyOptions>(builder.Configuration.GetSection(BlueskyOptions.SectionName));
builder.Services.Configure<MastodonOptions>(builder.Configuration.GetSection(MastodonOptions.SectionName));
builder.Services.Configure<ApiKeyOptions>(builder.Configuration.GetSection(ApiKeyOptions.SectionName));
builder.Services
	.AddOptions<LinkedInOptions>()
	.Bind(builder.Configuration.GetSection(LinkedInOptions.SectionName))
	.ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<LinkedInOptions>>(
	new OptionsValidatorAdapter<LinkedInOptions>(o => o.Validate()));
builder.Services
	.AddOptions<BlogPromotionOptions>()
	.Bind(builder.Configuration.GetSection(BlogPromotionOptions.SectionName))
	.ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<BlogPromotionOptions>>(
	new OptionsValidatorAdapter<BlogPromotionOptions>(o => o.Validate()));
builder.Services
	.AddOptions<ScheduledSocialPostOptions>()
	.Bind(builder.Configuration.GetSection(ScheduledSocialPostOptions.SectionName))
	.ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<ScheduledSocialPostOptions>>(
	new OptionsValidatorAdapter<ScheduledSocialPostOptions>(o => o.Validate()));
builder.Services
	.AddOptions<TipOfDayOptions>()
	.Bind(builder.Configuration.GetSection(TipOfDayOptions.SectionName))
	.ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<TipOfDayOptions>>(
	new OptionsValidatorAdapter<TipOfDayOptions>(o => o.Validate()));
builder.Services
	.AddOptions<JobSchedulerOptions>()
	.Bind(builder.Configuration.GetSection(JobSchedulerOptions.SectionName))
	.ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<JobSchedulerOptions>>(
	new OptionsValidatorAdapter<JobSchedulerOptions>(o => o.Validate()));

builder.Services.AddOptions<EmailOptions>()
	.Bind(builder.Configuration.GetSection(EmailOptions.SectionName))
	.Validate(o => o.DailyDigestHourEastern is >= -1 and <= 23, "Email:DailyDigestHourEastern must be -1 or 0 through 23.")
	.ValidateOnStart();

builder.Services
	.AddAuthentication(ApiKeyAuthHandler.SchemeName)
	.AddScheme<AuthenticationSchemeOptions, ApiKeyAuthHandler>(ApiKeyAuthHandler.SchemeName, null);

builder.Services.AddAuthorization();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<OAuthStateService>();
builder.Services.AddRateLimiter(LinkedInReconnectEndpoint.ConfigureRateLimit);
builder.Services.AddFastEndpoints();
builder.Services.SwaggerDocument(options =>
{
	options.DocumentSettings = settings =>
	{
		settings.Title = "BarretApi";
		settings.Version = "v1";
	};
});

builder.Services.AddHttpClient<BlueskyClient>(client =>
{
	client.BaseAddress = new Uri(
		builder.Configuration["Bluesky:ServiceUrl"] ?? "https://bsky.social");
});

builder.Services.AddHttpClient<MastodonClient>((sp, client) =>
{
	var mastodonOptions = builder.Configuration.GetSection(MastodonOptions.SectionName);
	client.BaseAddress = new Uri(mastodonOptions["InstanceUrl"] ?? "https://mastodon.social");
});

builder.Services.AddHttpClient<LinkedInClient>((sp, client) =>
{
	var linkedInOptions = builder.Configuration.GetSection(LinkedInOptions.SectionName);
	client.BaseAddress = new Uri(linkedInOptions["ApiBaseUrl"] ?? "https://api.linkedin.com");
});

builder.Services.AddSingleton(sp => ActivatorUtilities.CreateInstance<LinkedInTokenProvider>(sp,
	sp.GetRequiredService<IHttpClientFactory>().CreateClient("LinkedInOAuth")));

builder.Services.AddHttpClient("LinkedInOAuth", (sp, client) =>
{
	var linkedInOptions = builder.Configuration.GetSection(LinkedInOptions.SectionName);
	client.BaseAddress = new Uri(linkedInOptions["OAuthBaseUrl"] ?? "https://www.linkedin.com");
});

builder.Services.AddSingleton<ILinkedInTokenStore, AzureTableLinkedInTokenStore>();

builder.Services.AddHttpClient<ImageDownloadService>();
builder.Services.Configure<YouTubeOptions>(builder.Configuration.GetSection(YouTubeOptions.SectionName));
builder.Services.AddHttpClient<YouTubeUploadsClient>()
	.RedactLoggedHeaders([YouTubeUploadsClient.ApiKeyHeader])
	.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
	{
		AllowAutoRedirect = false,
		PooledConnectionLifetime = TimeSpan.FromMinutes(10)
	});
builder.Services.AddHttpClient<IBlogFeedReader, RssBlogFeedReader>();

builder.Services.AddSingleton<ISocialPlatformClient>(sp =>
	sp.GetRequiredService<BlueskyClient>());
builder.Services.AddSingleton<ISocialPlatformClient>(sp =>
	sp.GetRequiredService<MastodonClient>());
builder.Services.AddSingleton<ISocialPlatformClient>(sp =>
	sp.GetRequiredService<LinkedInClient>());
builder.Services.AddSingleton<ITextShorteningService, TextShorteningService>();
builder.Services.AddSingleton<ITextSplitterService, TextSplitterService>();
builder.Services.AddSingleton<IHashtagService, HashtagService>();
builder.Services.AddSingleton<IImageDownloadService>(sp =>
	sp.GetRequiredService<ImageDownloadService>());
builder.Services.AddSingleton<IBlogPostPromotionRepository, AzureTableBlogPostPromotionRepository>();
builder.Services.AddSingleton<IScheduledSocialPostRepository, AzureTableScheduledSocialPostRepository>();
builder.Services.AddSingleton<IPostHistoryRepository, AzureTablePostHistoryRepository>();
builder.Services.AddSingleton<PostHistoryWriter>();
builder.Services.AddSingleton<HistoryRetrySources>();
builder.Services.AddSingleton<IHistoryRetryService, HistoryRetryService>();
builder.Services.AddSingleton<IScheduledPostImageStore, AzureBlobScheduledPostImageStore>();
builder.Services.AddSingleton<ITipOfDayRepository, AzureTableTipOfDayRepository>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<AzureTableScheduledJobRepository>();
builder.Services.AddSingleton<IScheduledJobRepository>(sp => sp.GetRequiredService<AzureTableScheduledJobRepository>());
builder.Services.AddSingleton<IPublishingRuleStore>(sp => sp.GetRequiredService<AzureTableScheduledJobRepository>());
builder.Services.AddSingleton<PublishingGate>();
builder.Services.AddSingleton<IJobRunRepository, AzureTableJobRunRepository>();
builder.Services.AddSingleton<IScheduledJobHandler, ProcessScheduledPostsJobHandler>();
builder.Services.AddSingleton<IScheduledJobHandler, RssPromotionJobHandler>();
builder.Services.AddSingleton<IScheduledJobHandler, RssRandomJobHandler>();
builder.Services.AddSingleton<OnThisDayService>();
builder.Services.AddSingleton<IScheduledJobHandler, OnThisDayJobHandler>();
builder.Services.AddSingleton<IScheduledJobHandler, GitHubReleaseJobHandler>();
builder.Services.AddSingleton<GitHubReleaseService>();
builder.Services.AddSingleton<ISourcePublicationClaims>(sp => sp.GetRequiredService<AzureTableScheduledJobRepository>());
builder.Services.AddSingleton<SourcePostService>();
builder.Services.AddSingleton<IScheduledJobHandler>(sp => new SourcePostJobHandler(SourcePostCommand.GitHub, sp.GetRequiredService<SourcePostService>()));
builder.Services.AddSingleton<IScheduledJobHandler>(sp => new SourcePostJobHandler(SourcePostCommand.Nasa, sp.GetRequiredService<SourcePostService>()));
builder.Services.AddHttpClient<IEarthObservatoryReader, EarthObservatoryReader>();
builder.Services.AddHttpClient<IGitHubActivityReader, GitHubActivityReader>(ConfigureGitHubClient);
builder.Services.AddSingleton<IGitHubReleaseClaims, AzureTableGitHubReleaseClaims>();
builder.Services.AddSingleton<IScheduledJobHandler, TipOfDayJobHandler>();
builder.Services.AddSingleton<IScheduledJobHandler, NasaApodJobHandler>();
builder.Services.AddSingleton<IScheduledJobHandler, SatelliteJobHandler>();
builder.Services.AddSingleton<IScheduledJobHandler, PurgeJobRunsJobHandler>();
builder.Services.AddSingleton<JobHandlerRegistry>();
builder.Services.AddSingleton<JobDispatcher>();
builder.Services.AddSingleton<BuiltInJobSeeder>();
builder.Services.AddSingleton<SchedulerMonitor>();
builder.Services.AddSingleton<LinkedInExpiryMonitor>();
builder.Services.AddSingleton<TipInventoryMonitor>();
builder.Services.AddSingleton<ActivityDigest>();
builder.Services.AddSingleton<PublishingAnalytics>();
builder.Services.AddHealthChecks().AddCheck<SchedulerHealthCheck>("scheduler");
builder.Services.AddHostedService<JobSchedulerHostedService>();
builder.Services.AddHostedService<MonitoringHostedService>();
builder.Services.AddSingleton<IEmailRateLimiter>(sp =>
{
	var storage = sp.GetRequiredService<IOptions<ScheduledSocialPostOptions>>().Value.TableStorage;
	var clock = sp.GetRequiredService<TimeProvider>();
	if (string.IsNullOrWhiteSpace(storage.ConnectionString) && string.IsNullOrWhiteSpace(storage.AccountEndpoint))
	{
		return new InMemoryEmailRateLimiter(clock);
	}

	var client = !string.IsNullOrWhiteSpace(storage.ConnectionString)
		? new Azure.Data.Tables.TableServiceClient(storage.ConnectionString)
		: new Azure.Data.Tables.TableServiceClient(new Uri(storage.AccountEndpoint), new Azure.Identity.DefaultAzureCredential());
	return new AzureTableEmailRateLimiter(client, clock, sp.GetRequiredService<ILogger<AzureTableEmailRateLimiter>>());
});
builder.Services.AddSingleton<IEmailNotificationService, SmtpEmailNotificationService>();
builder.Services.AddDataProtection();
builder.Services.AddSingleton<EmailRetryLinks>();
builder.Services.AddSingleton<IEmailRetryLinkFactory>(sp => sp.GetRequiredService<EmailRetryLinks>());
builder.Services.AddSingleton<TestFailureNotificationService>();
builder.Services.AddSingleton<IBlogPromotionOrchestrator, BlogPromotionOrchestrator>();
builder.Services.AddSingleton<IScheduledSocialPostProcessor, ScheduledSocialPostProcessor>();
builder.Services.AddSingleton<SocialPostService>();
builder.Services.AddSingleton<ScheduledPostManagementService>();
builder.Services.AddSingleton<ArchiveCooldown>();
builder.Services.AddSingleton<RssRandomPostService>();
builder.Services.AddSingleton<IRssRandomPostService>(sp => sp.GetRequiredService<RssRandomPostService>());
builder.Services.AddSingleton<TipOfDayService>();
builder.Services.AddSingleton<ITipOfDayService>(sp => sp.GetRequiredService<TipOfDayService>());

builder.Services.Configure<NasaApodOptions>(builder.Configuration.GetSection(NasaApodOptions.SectionName));
builder.Services.AddHttpClient<NasaApodClient>((sp, client) =>
{
	client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddSingleton<INasaApodClient>(sp => sp.GetRequiredService<NasaApodClient>());
builder.Services.AddSingleton<IImageResizer, SkiaImageResizer>();
builder.Services.AddSingleton<NasaApodPostService>();
builder.Services.AddSingleton<INasaApodPostService>(sp => sp.GetRequiredService<NasaApodPostService>());

builder.Services.Configure<NasaGibsOptions>(builder.Configuration.GetSection(NasaGibsOptions.SectionName));
builder.Services.AddHttpClient<NasaGibsClient>((sp, client) =>
{
	var gibsOptions = builder.Configuration.GetSection(NasaGibsOptions.SectionName);
	client.BaseAddress = new Uri(
		gibsOptions["BaseUrl"] ?? "https://wvs.earthdata.nasa.gov");
	client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddSingleton<INasaGibsClient>(sp => sp.GetRequiredService<NasaGibsClient>());
builder.Services.AddSingleton<NasaGibsPostService>();
builder.Services.AddSingleton<INasaGibsPostService>(sp => sp.GetRequiredService<NasaGibsPostService>());

builder.Services.AddHttpClient<DiceBearAvatarClient>(client =>
{
	client.BaseAddress = new Uri("https://api.dicebear.com/");
	client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddSingleton<IDiceBearAvatarClient>(sp =>
	sp.GetRequiredService<DiceBearAvatarClient>());

builder.Services.AddHttpClient<AngleSharpHtmlTextExtractor>();
builder.Services.AddSingleton<IHtmlTextExtractor>(sp =>
	sp.GetRequiredService<AngleSharpHtmlTextExtractor>());
builder.Services.AddSingleton<IWordCloudGenerator, SkiaWordCloudGenerator>();
builder.Services.AddSingleton<TextAnalysisService>();

builder.Services.AddSingleton<ISocialCardGenerator, SkiaSocialCardGenerator>();
builder.Services.AddSingleton<ISignboardGenerator, SkiaSignboardGenerator>();
builder.Services.AddSingleton<SignboardPostService>();

builder.Services.Configure<GitHubOptions>(builder.Configuration.GetSection(GitHubOptions.SectionName));
builder.Services.AddSingleton<IGitHubTokenStore, AzureTableGitHubTokenStore>();
builder.Services.AddSingleton<IGitHubRepositoryStore, AzureTableGitHubRepositoryStore>();
builder.Services.AddSingleton<GitHubTokenProvider>();
builder.Services.AddHttpClient<IGitHubClient, GitHubClient>(ConfigureGitHubClient);
builder.Services.AddHttpClient<IGitHubReleaseReader, GitHubReleaseReader>(ConfigureGitHubClient);

static void ConfigureGitHubClient(IServiceProvider sp, HttpClient client)
{
	var gitHubOptions = sp.GetRequiredService<IOptions<GitHubOptions>>().Value;
	client.BaseAddress = new Uri(gitHubOptions.ApiBaseUrl.TrimEnd('/') + "/");
	client.DefaultRequestHeaders.Add("User-Agent", "BarretApi");
	client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
	client.DefaultRequestHeaders.Accept.Add(
		new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
}

builder.Services.Configure<HeroImageOptions>(o =>
{
	var contentRoot = builder.Environment.ContentRootPath;
	o.FaceImagePath = Path.Combine(contentRoot, "images", "barretcircle2.png");
	o.LogoImagePath = Path.Combine(contentRoot, "images", "barret-blake-logo-1024.png");
	o.DefaultBackgroundPath = Path.Combine(contentRoot, "images", "generic-background.jpg");
});
builder.Services.AddScoped<IHeroImageGenerator, SkiaHeroImageGenerator>();

var app = builder.Build();

// JobHandlerRegistry is registered as a singleton, so it is normally built lazily on first
// use. Resolving it here forces its constructor to run at startup, so a duplicate or blank
// JobType fails the app at boot instead of on the first tick or the first /api/jobs request.
app.Services.GetRequiredService<JobHandlerRegistry>();

// Seeds the built-in purge-job-runs definition if it is missing. Never overwrites an
// existing row, so a paused or retuned job survives a restart. Seeding is best-effort:
// bounded so a slow or unreachable table cannot delay startup (this app runs with Always
// On, so a hung startup delays App Service marking the instance healthy). Storage and
// timeout failures are both swallowed inside SeedAsync so the API still starts.
using var seedTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
await app.Services.GetRequiredService<BuiltInJobSeeder>().SeedAsync(seedTimeout.Token);

app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseFastEndpoints();

if (app.Environment.IsDevelopment())
{
	app.UseSwaggerGen();
}

app.MapDefaultEndpoints();

app.Run();
