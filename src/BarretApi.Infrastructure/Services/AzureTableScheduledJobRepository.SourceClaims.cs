using Azure;
using Azure.Data.Tables;
using BarretApi.Core.Interfaces;

namespace BarretApi.Infrastructure.Services;

public sealed partial class AzureTableScheduledJobRepository : ISourcePublicationClaims
{
	public async Task<bool> TryClaimAsync(string source, string key, CancellationToken ct)
	{
		await EnsureInitializedAsync(ct);
		try
		{
			await _tableClient.AddEntityAsync(new TableEntity($"{PartitionKey}-source-{source}", key), ct);
			return true;
		}
		catch (RequestFailedException ex) when (ex.Status == 409)
		{
			return false;
		}
	}
}
