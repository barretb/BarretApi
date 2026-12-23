using System.Globalization;
using Azure;
using Azure.Data.Tables;
using Azure.Identity;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using Microsoft.Extensions.Options;

namespace BarretApi.Infrastructure.GitHub;

public sealed class AzureTableGitHubReleaseClaims : IGitHubReleaseClaims
{
	private const string TableName = "githubreleaseclaims";
	private readonly TableClient _table;
	private volatile bool _initialized;

	public AzureTableGitHubReleaseClaims(IOptions<ScheduledSocialPostOptions> options)
	{
		var storage = options.Value.TableStorage;
		_table = !string.IsNullOrWhiteSpace(storage.ConnectionString)
			? new TableClient(storage.ConnectionString, TableName)
			: new TableClient(new Uri(storage.AccountEndpoint), TableName, new DefaultAzureCredential());
	}

	internal AzureTableGitHubReleaseClaims(TableClient table)
	{
		_table = table;
	}

	private static string Partition(string repository)
	{
		return repository.ToLowerInvariant().Replace('/', ':');
	}

	private async Task EnsureTableAsync(CancellationToken ct)
	{
		if (!_initialized)
		{
			await _table.CreateIfNotExistsAsync(ct);
			_initialized = true;
		}
	}

	public async Task<IReadOnlySet<long>> GetClaimedAsync(string repository, CancellationToken ct)
	{
		await EnsureTableAsync(ct);
		var ids = new HashSet<long>();
		var filter = TableClient.CreateQueryFilter($"PartitionKey eq {Partition(repository)}");
		await foreach (var row in _table.QueryAsync<TableEntity>(filter, select: ["RowKey"], cancellationToken: ct))
		{
			ids.Add(long.Parse(row.RowKey, CultureInfo.InvariantCulture));
		}
		return ids;
	}

	public async Task<bool> TryClaimAsync(string repository, long releaseId, CancellationToken ct)
	{
		await EnsureTableAsync(ct);
		var row = new TableEntity(Partition(repository), releaseId.ToString(CultureInfo.InvariantCulture));
		try
		{
			// The first insert wins. Never release on a timeout or after a partial delivery.
			await _table.AddEntityAsync(row, ct);
			return true;
		}
		catch (RequestFailedException ex) when (ex.Status == 409)
		{
			return false;
		}
	}
}
