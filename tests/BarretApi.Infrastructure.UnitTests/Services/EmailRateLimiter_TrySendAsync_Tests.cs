using Azure;
using Azure.Data.Tables;
using BarretApi.Infrastructure.Services;
using BarretApi.Infrastructure.UnitTests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;

namespace BarretApi.Infrastructure.UnitTests.Services;

public sealed class EmailRateLimiter_TrySendAsync_Tests
{
	private const string Key = "job:from-my-youtube-channel";
	private const string Partition = "PostTypeNotifications";
	private readonly TableServiceClient _storage = Substitute.For<TableServiceClient>();
	private readonly TableClient _table = Substitute.For<TableClient>();
	private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
	private DateTimeOffset _now = new(2026, 12, 20, 1, 15, 0, TimeSpan.Zero);
	private int _sent;

	public EmailRateLimiter_TrySendAsync_Tests()
	{
		_clock.GetUtcNow().Returns(_ => _now);
		_storage.GetTableClient("EmailRateLimit").Returns(_table);
		_table.GetEntityIfExistsAsync<TableEntity>(Partition, Key, cancellationToken: Arg.Any<CancellationToken>())
			.Returns(Substitute.For<NullableResponse<TableEntity>>());
		_table.AddEntityAsync(Arg.Any<TableEntity>(), Arg.Any<CancellationToken>()).Returns(new FakeResponse("claimed"));
		_table.UpdateEntityAsync(Arg.Any<TableEntity>(), Arg.Any<ETag>(), TableUpdateMode.Replace, Arg.Any<CancellationToken>())
			.Returns(new FakeResponse("updated"));
	}

	[Fact]
	public async Task AllowsNextFailureExactlyFourHoursAfterAcceptance_GivenRepeatedFailures()
	{
		var limiter = new InMemoryEmailRateLimiter(_clock);
		await limiter.TrySendAsync(Key, _ =>
		{
			_now = _now.AddMinutes(1);
			return Task.CompletedTask;
		});

		for (var i = 1; i < 16; i++)
		{
			_now = _now.AddMinutes(15);
			(await limiter.TrySendAsync(Key, AcceptAsync)).ShouldBeFalse();
		}
		_now = _now.AddMinutes(15);
		(await limiter.TrySendAsync(Key, AcceptAsync)).ShouldBeTrue();
		(await limiter.TrySendAsync(Key, AcceptAsync)).ShouldBeFalse();
		_sent.ShouldBe(1);
	}

	[Fact]
	public async Task BlocksOnlyTheSameJob_GivenConcurrentSends()
	{
		var limiter = new InMemoryEmailRateLimiter(_clock);
		var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var first = limiter.TrySendAsync(Key, _ => completion.Task);

		(await limiter.TrySendAsync(Key, AcceptAsync)).ShouldBeFalse();
		(await limiter.TrySendAsync("job:new-blog-post", AcceptAsync)).ShouldBeTrue();
		completion.SetResult();

		(await first).ShouldBeTrue();
		_sent.ShouldBe(1);
	}

	[Fact]
	public async Task RespectsStoredWindowAcrossInstances_GivenRecentAlert()
	{
		var expires = _now.AddHours(4);
		ExistingWindow(expires);
		_now = expires.AddTicks(-1);
		(await AzureLimiter().TrySendAsync(Key, AcceptAsync)).ShouldBeFalse();

		_now = expires;
		(await AzureLimiter().TrySendAsync(Key, AcceptAsync)).ShouldBeTrue();

		_sent.ShouldBe(1);
		await _table.Received(1).UpdateEntityAsync(Arg.Any<TableEntity>(), new ETag("existing"),
			TableUpdateMode.Replace, Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task SavesWindowFromAcceptance_GivenSlowSmtp()
	{
		await AzureLimiter().TrySendAsync(Key, _ =>
		{
			_now = _now.AddMinutes(2);
			return Task.CompletedTask;
		});

		await _table.Received(1).UpdateEntityAsync(Arg.Is<TableEntity>(row => row != null && row.RowKey == Key
			&& row.GetDateTimeOffset("LastEmailSentUtc") == _now && row.GetDateTimeOffset("NextAllowedUtc") == _now.AddHours(4)),
			new FakeResponse("claimed").Headers.ETag!.Value, TableUpdateMode.Replace, Arg.Any<CancellationToken>());
	}

	[Theory]
	[InlineData(409)]
	[InlineData(412)]
	public async Task SkipsSmtp_GivenCompetingWorker(int status)
	{
		if (status == 409)
		{
			_table.AddEntityAsync(Arg.Any<TableEntity>(), Arg.Any<CancellationToken>())
				.ThrowsAsync(new RequestFailedException(409, "already reserved"));
		}
		else
		{
			ExistingWindow(_now.AddMinutes(-1));
			_table.UpdateEntityAsync(Arg.Any<TableEntity>(), Arg.Any<ETag>(), TableUpdateMode.Replace, Arg.Any<CancellationToken>())
				.ThrowsAsync(new RequestFailedException(412, "stale version"));
		}

		(await AzureLimiter().TrySendAsync(Key, AcceptAsync)).ShouldBeFalse();

		_sent.ShouldBe(0);
	}

	[Fact]
	public async Task ReleasesReservation_GivenRejectedMessage()
	{
		await Should.ThrowAsync<IOException>(() => AzureLimiter().TrySendAsync(Key, _ => throw new IOException("Rejected")));

		await _table.Received(1).UpdateEntityAsync(Arg.Is<TableEntity>(row => row != null && !row.ContainsKey("NextAllowedUtc")),
			new FakeResponse("claimed").Headers.ETag!.Value, TableUpdateMode.Replace, Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task AvoidsUncontrolledSends_GivenStorageOutage()
	{
		_table.AddEntityAsync(Arg.Any<TableEntity>(), Arg.Any<CancellationToken>())
			.ThrowsAsync(new RequestFailedException(503, "unavailable"));

		await Should.ThrowAsync<RequestFailedException>(() => AzureLimiter().TrySendAsync(Key, AcceptAsync));

		_sent.ShouldBe(0);
	}

	[Fact]
	public async Task PersistsExactDeadline_GivenCredentialReminder()
	{
		var expiry = _now.AddDays(7);

		await AzureLimiter().TrySendAsync(Key, AcceptAsync, suppressUntilUtc: expiry);

		await _table.Received(1).UpdateEntityAsync(Arg.Is<TableEntity>(row => row != null
			&& row.GetDateTimeOffset("NextAllowedUtc") == expiry), Arg.Any<ETag>(),
			TableUpdateMode.Replace, Arg.Any<CancellationToken>());
	}

	private void ExistingWindow(DateTimeOffset expires)
	{
		var row = new TableEntity(Partition, Key) { ETag = new ETag("existing"), ["NextAllowedUtc"] = expires };
		_table.GetEntityIfExistsAsync<TableEntity>(Partition, Key, cancellationToken: Arg.Any<CancellationToken>())
			.Returns(Response.FromValue(row, new FakeResponse()));
	}

	private AzureTableEmailRateLimiter AzureLimiter()
	{
		return new AzureTableEmailRateLimiter(_storage, _clock, NullLogger<AzureTableEmailRateLimiter>.Instance);
	}

	private Task AcceptAsync(CancellationToken ct)
	{
		_sent++;
		return Task.CompletedTask;
	}
}
