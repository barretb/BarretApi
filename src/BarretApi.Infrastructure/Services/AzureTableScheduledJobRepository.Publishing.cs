using System.Text.Json;
using Azure;
using Azure.Data.Tables;
using BarretApi.Core.Models;

namespace BarretApi.Infrastructure.Services;

public sealed partial class AzureTableScheduledJobRepository
{
	private string PublishingPartition => $"{PartitionKey}-publishing";
	private const string StateKey = "rules";

	public async Task<PublishingState> ReadAsync(CancellationToken ct)
	{
		var row = await ReadPublishingRowAsync(StateKey, ct);
		return row is null ? new(new PublishingRules())
			: ReadValue<PublishingState>(row) with { Version = row.ETag.ToString() };
	}

	public async Task<PublishedLink?> FindAsync(string key, CancellationToken ct)
	{
		var row = await ReadPublishingRowAsync(key, ct);
		return row is null ? null : ReadValue<PublishedLink>(row);
	}

	private async Task<TableEntity?> ReadPublishingRowAsync(string key, CancellationToken ct)
	{
		await EnsureInitializedAsync(ct);
		var result = await _tableClient.GetEntityIfExistsAsync<TableEntity>(PublishingPartition, key, cancellationToken: ct);
		return result.HasValue ? result.Value : null;
	}

	private static T ReadValue<T>(TableEntity entity) where T : class
	{
		return JsonSerializer.Deserialize<T>(entity.GetString("Value") ?? "")
			?? throw new InvalidDataException("Invalid publishing state.");
	}

	// Every link change also advances the rules row's ETag in the same partition.
	// This prevents racing workers from both taking the same slot, even across restarts.
	public async Task<bool> TrySaveAsync(PublishingState state, string? key, PublishedLink? replacement, CancellationToken ct)
	{
		await EnsureInitializedAsync(ct);
		var row = new TableEntity(PublishingPartition, StateKey)
		{
			["Value"] = JsonSerializer.Serialize(state with { Version = null })
		};
		var batch = new List<TableTransactionAction>
		{
			state.Version is null ? new(TableTransactionActionType.Add, row)
				: new(TableTransactionActionType.UpdateReplace, row, new ETag(state.Version))
		};
		if (key is not null)
		{
			var link = new TableEntity(PublishingPartition, key);
			if (replacement is null)
			{
				batch.Add(new(TableTransactionActionType.Delete, link, ETag.All));
			}
			else
			{
				link["Value"] = JsonSerializer.Serialize(replacement);
				batch.Add(new(TableTransactionActionType.UpsertReplace, link));
			}
		}

		try
		{
			await _tableClient.SubmitTransactionAsync(batch, ct);
			return true;
		}
		catch (RequestFailedException ex) when (ex.Status is 409 or 412)
		{
			return false;
		}
	}
}
