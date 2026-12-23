using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using BarretApi.Core.Services.Jobs;

namespace BarretApi.Core.Services;

internal sealed record PublicationReservation(PublishingSlot Slot, PublishingSlot? Previous, string? Key, PublishedLink? PriorLink);
internal sealed class PublishingHeldException : Exception;

public sealed class PublishingGate(IPublishingRuleStore store, TimeProvider clock)
{
	private readonly IPublishingRuleStore _store = store;
	private readonly TimeProvider _clock = clock;
	private const int MaxAttempts = 8;

	public Task<PublishingState> ReadAsync(CancellationToken ct)
	{
		return _store.ReadAsync(ct);
	}

	public Task<PublishingState> SetRulesAsync(PublishingRules rules, CancellationToken ct)
	{
		if (rules.Validate() is { } error)
		{
			throw new ArgumentException(error, nameof(rules));
		}
		return ChangeAsync(state => state with { Rules = rules }, ct);
	}

	public Task<PublishingState> MergeTemplatesAsync(Dictionary<string, PublishingTemplate> templates, CancellationToken ct)
	{
		return ChangeAsync(state =>
		{
			var updated = new Dictionary<string, PublishingTemplate>(state.Templates);
			foreach (var item in templates)
			{
				updated[item.Key] = item.Value;
			}
			if (!PublishingTemplate.ValidCatalog(updated))
			{
				throw new ArgumentException("Invalid template or catalog larger than 30000 serialized characters.", nameof(templates));
			}
			return state with { Templates = updated };
		}, ct);
	}

	public Task<PublishingState> DeleteTemplateAsync(string name, CancellationToken ct)
	{
		return ChangeAsync(state =>
		{
			var updated = new Dictionary<string, PublishingTemplate>(state.Templates);
			updated.Remove(name);
			return state with { Templates = updated };
		}, ct);
	}

	public Task<PublishingState> SetPauseAsync(int minutes, CancellationToken ct)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(minutes);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(minutes, 43200);
		DateTimeOffset? until = minutes == 0 ? null : _clock.GetUtcNow().AddMinutes(minutes);
		return ChangeAsync(state => state with { PausedUntilUtc = until }, ct);
	}

	private async Task<PublishingState> ChangeAsync(Func<PublishingState, PublishingState> apply, CancellationToken ct)
	{
		for (var i = 0; i < MaxAttempts; i++)
		{
			var updated = apply(await ReadAsync(ct));
			if (await _store.TrySaveAsync(updated, null, null, ct))
			{
				return updated;
			}
		}
		throw new InvalidOperationException("Publishing rules changed concurrently. Retry the update.");
	}

	internal static bool AppliesTo(ScheduledJobRecord job)
	{
		var type = job.JobType.Trim().ToLowerInvariant();
		if (type is "rss-random" or "github-release" or OnThisDayCommand.Source or SourcePostCommand.GitHub or SourcePostCommand.Nasa)
		{
			try
			{
				return JobArguments.Deserialize<PreviewArguments>(job.ArgumentsJson)?.DryRun != true;
			}
			catch (JsonException)
			{
				// Leave malformed arguments to the regular handler validation.
				return false;
			}
		}
		return type is "rss-promotion" or "tip-of-day" or "satellite" or "nasa-apod";
	}

	private sealed record PreviewArguments(bool DryRun);

	internal async Task<PublicationReservation?> ReserveAsync(string? url, string? origin, bool reminder, CancellationToken ct)
	{
		for (var i = 0; i < MaxAttempts; i++)
		{
			var state = await ReadAsync(ct);
			var days = state.Rules.DuplicateWindowDays;
			var key = days > 0 && url is not null ? Hash(Normalize(url)) : null;
			var prior = key is null ? null : await _store.FindAsync(key, ct);
			var now = _clock.GetUtcNow();
			var owner = origin is null ? null : Hash(origin);
			if (prior is not null && prior.Slot.StartedUtc > now.AddDays(-days)
				&& !(reminder && owner is not null && owner == prior.Origin))
			{
				return null;
			}
			if (state.HoldReason(now) is not null)
			{
				throw new PublishingHeldException();
			}

			var slot = new PublishingSlot(Guid.NewGuid().ToString("N"), now);
			var link = key is null ? null : new PublishedLink(key, owner, slot);
			if (await _store.TrySaveAsync(state with { Last = slot }, key, link, ct))
			{
				return new(slot, state.Last, key, prior);
			}
		}
		throw new PublishingHeldException();
	}

	// Release definitive rejections and lost source claims. Keep ambiguous deliveries reserved.
	internal async Task ReleaseAsync(PublicationReservation reservation)
	{
		var ct = CancellationToken.None;
		for (var i = 0; i < MaxAttempts; i++)
		{
			var state = await ReadAsync(ct);
			var key = reservation.Key;
			if (key is not null && (await _store.FindAsync(key, ct))?.Slot.Id != reservation.Slot.Id)
			{
				key = null;
			}
			if (state.Last?.Id == reservation.Slot.Id)
			{
				state = state with { Last = reservation.Previous };
			}
			else if (key is null)
			{
				return;
			}
			if (await _store.TrySaveAsync(state, key, key is null ? null : reservation.PriorLink, ct))
			{
				return;
			}
		}
		throw new InvalidOperationException("Could not release the publishing reservation.");
	}

	private static string Hash(string value)
	{
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
	}

	private static string Normalize(string url)
	{
		if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
		{
			return url.Trim();
		}
		var parts = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
			.Where(p => !p.StartsWith("utm_", StringComparison.OrdinalIgnoreCase)
				&& !p.StartsWith("fbclid=", StringComparison.OrdinalIgnoreCase)
				&& !p.StartsWith("gclid=", StringComparison.OrdinalIgnoreCase));
		var query = string.Join("&", parts);
		return uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + (query.Length == 0 ? "" : "?" + query);
	}
}
