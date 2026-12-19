using System.Text.Json;
using System.Text.RegularExpressions;
using Azure;
using Azure.Data.Tables;
using Azure.Identity;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using Microsoft.Extensions.Options;

namespace BarretApi.Infrastructure.Services;

public sealed class AzureTablePostHistoryRepository : IPostHistoryRepository
{
	private const string TableName = "socialposthistory";
	private const int ChunkSize = 60 * 1024;
	private readonly TableClient _table;
	private readonly string _partition;
	private readonly SemaphoreSlim _initialization = new(1, 1);
	private volatile bool _ready;

	public AzureTablePostHistoryRepository(IOptions<ScheduledSocialPostOptions> options)
	{
		var storage = options.Value.TableStorage;
		_partition = storage.PartitionKey;
		_table = !string.IsNullOrWhiteSpace(storage.ConnectionString)
			? new TableClient(storage.ConnectionString, TableName)
			: new TableClient(new Uri(storage.AccountEndpoint), TableName, new DefaultAzureCredential());
	}

	public async Task AddAsync(PostHistoryDetails post, CancellationToken cancellationToken)
	{
		await EnsureTableAsync(cancellationToken);
		var entity = ToEntity(post, _partition);
		await _table.AddEntityAsync(entity, cancellationToken);
	}

	public async Task<PostHistoryDetails?> GetAsync(string id, CancellationToken cancellationToken)
	{
		await EnsureTableAsync(cancellationToken);
		var response = await _table.GetEntityIfExistsAsync<TableEntity>(_partition, id, cancellationToken: cancellationToken);
		return response.HasValue ? FromEntity(response.Value!) : null;
	}

	// Consume the selected failures before any provider request. Never release
	// the claim on timeout. A new failed attempt carries its own retry rights.
	public async Task<bool> TryClaimRetryAsync(PostHistoryDetails post, IReadOnlyList<string> platforms, CancellationToken cancellationToken)
	{
		if (string.IsNullOrEmpty(post.Version) || post.Version == "*" || platforms.Count == 0)
		{
			return false;
		}

		var remaining = (post.RetryablePlatforms ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
		if (!platforms.All(remaining.Remove))
		{
			return false;
		}
		var updated = post with { RetryablePlatforms = remaining.ToArray() };
		try
		{
			await _table.UpdateEntityAsync(ToEntity(updated, _partition), new ETag(post.Version),
				TableUpdateMode.Replace, cancellationToken);
			return true;
		}
		catch (RequestFailedException ex) when (ex.Status is 404 or 412)
		{
			return false;
		}
	}

	public async Task<PostHistoryPage> ListAsync(PostHistoryQuery query, CancellationToken cancellationToken)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(query.PageSize, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(query.PageSize, 100);
		var filter = BuildFilter(query, _partition);
		await EnsureTableAsync(cancellationToken);
		var posts = new List<PostHistoryDetails>(query.PageSize);
		var rows = _table.QueryAsync<TableEntity>(filter, query.PageSize + 1, cancellationToken: cancellationToken);
		await foreach (var row in rows.WithCancellation(cancellationToken))
		{
			if (posts.Count == query.PageSize)
			{
				return new PostHistoryPage(posts, posts[^1].Id);
			}

			posts.Add(FromEntity(row));
		}

		return new PostHistoryPage(posts, null);
	}

	internal static TableEntity ToEntity(PostHistoryDetails post, string partition)
	{
		var entity = new TableEntity(partition, post.Id)
		{
			["Kind"] = post.Kind.ToLowerInvariant(),
			["Source"] = post.Source,
			["Status"] = post.Status.ToLowerInvariant(),
			["JobName"] = post.Job?.Name.ToLowerInvariant(),
			["RetryBlob"] = post.RetryBlob,
			["ScheduledPostId"] = post.ScheduledPostId
		};
		foreach (var result in post.Results)
		{
			if (PlatformColumn(result.Platform) is { } column)
			{
				entity[column] = true;
			}
		}

		// A thread can exceed Azure's 64 KiB property limit. Keep the entire
		// attempt in one atomic entity, splitting the UTF-8 payload into binary chunks.
		var bytes = JsonSerializer.SerializeToUtf8Bytes(post);
		var count = 0;
		for (var offset = 0; offset < bytes.Length; offset += ChunkSize)
		{
			entity[$"Payload{count++}"] = bytes.AsSpan(offset, Math.Min(ChunkSize, bytes.Length - offset)).ToArray();
		}

		entity["Chunks"] = count;
		return entity;
	}

	internal static PostHistoryDetails FromEntity(TableEntity entity)
	{
		using var buffer = new MemoryStream();
		var count = entity.GetInt32("Chunks") ?? throw new InvalidDataException("Missing history payload.");
		for (var i = 0; i < count; i++)
		{
			buffer.Write(entity.GetBinary($"Payload{i}") ?? throw new InvalidDataException("Missing history chunk."));
		}

		buffer.Position = 0;
		var post = JsonSerializer.Deserialize<PostHistoryDetails>(buffer) ?? throw new InvalidDataException("Empty history payload.");
		return post with { Version = entity.ETag.ToString(), RetryBlob = entity.GetString("RetryBlob") };
	}

	internal static string BuildFilter(PostHistoryQuery query, string partition)
	{
		var filters = new List<string> { TableClient.CreateQueryFilter($"PartitionKey eq {partition}") };
		if (query.ContinuationToken is { } after)
		{
			if (!Regex.IsMatch(after, PostHistoryDetails.IdPattern))
			{
				throw new ArgumentException("Invalid history cursor.", nameof(query));
			}

			filters.Add(TableClient.CreateQueryFilter($"RowKey gt {after}"));
		}
		if (query.Kind is not null)
		{
			filters.Add(TableClient.CreateQueryFilter($"Kind eq {query.Kind.ToLowerInvariant()}"));
		}
		if (query.Status is not null)
		{
			filters.Add(TableClient.CreateQueryFilter($"Status eq {query.Status.ToLowerInvariant()}"));
		}
		if (query.Source is not null)
		{
			filters.Add(TableClient.CreateQueryFilter($"Source eq {query.Source.ToLowerInvariant()}"));
		}
		if (query.JobName is not null)
		{
			filters.Add(TableClient.CreateQueryFilter($"JobName eq {query.JobName.ToLowerInvariant()}"));
		}
		if (query.ScheduledPostId is not null)
		{
			filters.Add(TableClient.CreateQueryFilter($"ScheduledPostId eq {query.ScheduledPostId}"));
		}
		if (query.Platform is not null)
		{
			var column = PlatformColumn(query.Platform) ?? throw new ArgumentException("Invalid platform.", nameof(query));
			filters.Add(column + " eq true");
		}

		// Inverted tick prefixes sort newest first. Include all IDs at both boundaries.
		if (query.From is { } from)
		{
			var last = $"{DateTimeOffset.MaxValue.Ticks - from.UtcTicks:D19}~";
			filters.Add(TableClient.CreateQueryFilter($"RowKey lt {last}"));
		}
		if (query.To is { } to)
		{
			var first = $"{DateTimeOffset.MaxValue.Ticks - to.UtcTicks:D19}";
			filters.Add(TableClient.CreateQueryFilter($"RowKey ge {first}"));
		}
		return string.Join(" and ", filters);
	}

	private static string? PlatformColumn(string platform)
	{
		return platform.ToLowerInvariant() switch
		{
			"bluesky" => "HasBluesky",
			"mastodon" => "HasMastodon",
			"linkedin" => "HasLinkedIn",
			_ => null
		};
	}

	private async Task EnsureTableAsync(CancellationToken cancellationToken)
	{
		if (_ready)
		{
			return;
		}

		await _initialization.WaitAsync(cancellationToken);
		try
		{
			if (!_ready)
			{
				await _table.CreateIfNotExistsAsync(cancellationToken);
				_ready = true;
			}
		}
		finally
		{
			_initialization.Release();
		}
	}
}
