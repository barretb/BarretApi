using System.Security.Cryptography;
using System.Text;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

public sealed class ArchiveCooldownException()
	: InvalidOperationException("Feed returned no eligible entries. All matching archive posts are in their cooldown period.");

public sealed class ArchiveCooldown(IPostHistoryRepository history)
{
	private readonly IPostHistoryRepository _history = history;

	internal static string Identity(string feed, BlogFeedEntry entry)
	{
		var key = string.IsNullOrWhiteSpace(entry.EntryIdentity) ? Normalize(entry.CanonicalUrl) : entry.EntryIdentity;
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{feed}\n{key}")));
	}

	internal async Task ExcludeRecentAsync(List<BlogFeedEntry> eligible, string feed, DateTimeOffset cutoff, CancellationToken ct)
	{
		var identities = new HashSet<string>(StringComparer.Ordinal);
		var urls = new HashSet<string>(StringComparer.Ordinal);
		foreach (var source in new[] { "rss-random", OnThisDayCommand.Source })
		{
			var query = new PostHistoryQuery { Source = source, From = cutoff, PageSize = 100 };
			await CollectAsync(query, identities, urls, ct);
		}
		eligible.RemoveAll(e => urls.Contains(Normalize(e.CanonicalUrl)) || identities.Contains(Identity(feed, e)));
	}

	private async Task CollectAsync(PostHistoryQuery query, HashSet<string> identities, HashSet<string> urls, CancellationToken ct)
	{
		do
		{
			var page = await _history.ListAsync(query, ct);
			foreach (var post in page.Posts)
			{
				if (post.AttemptedAtUtc <= query.From || !post.Results.Any(HistoryRetryPolicy.HasReceipt))
				{
					continue;
				}
				if (post.ArchiveEntryIdentity is { } identity)
				{
					identities.Add(identity);
				}
				// Older archive receipts also preserve the original URL on the last line.
				urls.Add(Normalize(post.ArchiveUrl ?? post.Text[(post.Text.LastIndexOf('\n') + 1)..]));
			}
			query = query with { ContinuationToken = page.ContinuationToken };
		} while (query.ContinuationToken is not null);
	}

	private static string Normalize(string value)
	{
		var url = value.Trim();
		return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
			? uri.GetLeftPart(UriPartial.Query).TrimEnd('/') : url;
	}
}
