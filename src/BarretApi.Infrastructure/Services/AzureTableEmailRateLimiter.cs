using Azure;
using Azure.Data.Tables;
using BarretApi.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace BarretApi.Infrastructure.Services;

public sealed class AzureTableEmailRateLimiter(
	TableServiceClient storage,
	TimeProvider clock,
	ILogger<AzureTableEmailRateLimiter> logger) : IEmailRateLimiter
{
	private const string Partition = "PostTypeNotifications";
	private readonly TableClient _table = storage.GetTableClient("EmailRateLimit");
	private readonly TimeProvider _clock = clock;
	private readonly ILogger<AzureTableEmailRateLimiter> _logger = logger;
	private volatile bool _ready;

	public async Task<bool> TrySendAsync(string key, Func<CancellationToken, Task> sendAsync,
		CancellationToken cancellationToken = default, DateTimeOffset? suppressUntilUtc = null)
	{
		var reservation = await TryReserveAsync(key, cancellationToken);
		if (reservation is null)
		{
			return false;
		}

		var accepted = false;
		try
		{
			await sendAsync(cancellationToken);
			accepted = true;
			return true;
		}
		finally
		{
			// The request can be cancelled after SMTP accepts the message.
			await FinishAsync(reservation, accepted, suppressUntilUtc);
		}
	}

	private async Task<TableEntity?> TryReserveAsync(string key, CancellationToken ct)
	{
		if (!_ready)
		{
			await _table.CreateIfNotExistsAsync(ct);
			_ready = true;
		}

		var current = await _table.GetEntityIfExistsAsync<TableEntity>(Partition, key, cancellationToken: ct);
		var row = current.HasValue ? current.Value! : new TableEntity(Partition, key);
		var now = _clock.GetUtcNow();
		if (row.GetDateTimeOffset("NextAllowedUtc") > now)
		{
			return null;
		}

		// Reserve before SMTP so concurrent workers and restarts cannot double-send.
		// A crash leaves a bounded hold even if the final write never runs.
		row["NextAllowedUtc"] = now + IEmailRateLimiter.Window;
		try
		{
			var response = current.HasValue
				? await _table.UpdateEntityAsync(row, row.ETag, TableUpdateMode.Replace, ct)
				: await _table.AddEntityAsync(row, ct);
			row.ETag = response.Headers.ETag ?? throw new InvalidOperationException("Missing email reservation ETag.");
			return row;
		}
		catch (RequestFailedException ex) when (ex.Status is 409 or 412)
		{
			return null;
		}
	}

	private async Task FinishAsync(TableEntity row, bool accepted, DateTimeOffset? suppressUntilUtc)
	{
		try
		{
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
			if (accepted)
			{
				var now = _clock.GetUtcNow();
				row["LastEmailSentUtc"] = now;
				row["NextAllowedUtc"] = suppressUntilUtc ?? now + IEmailRateLimiter.Window;
			}
			else
			{
				row.Remove("NextAllowedUtc");
			}
			await _table.UpdateEntityAsync(row, row.ETag, TableUpdateMode.Replace, timeout.Token);
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Unable to finalize email reservation for {Key}. SMTP accepted: {Accepted}", row.RowKey, accepted);
		}
	}
}
