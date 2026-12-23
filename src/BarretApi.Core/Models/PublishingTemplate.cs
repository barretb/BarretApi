using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace BarretApi.Core.Models;

public sealed record TemplateFields(string Title, string Url, string Author, DateTimeOffset Date)
{
	public static TemplateFields FromEntry(BlogFeedEntry entry)
	{
		return new(entry.Title, entry.CanonicalUrl, string.Join(", ", entry.Authors), entry.PublishedAtUtc);
	}
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PlatformContent(string? Text = null, string[]? Hashtags = null, ImageUrl[]? Images = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed partial record PublishingTemplate(PlatformContent? Default = null, PlatformContent? Bluesky = null,
	PlatformContent? Mastodon = null, PlatformContent? LinkedIn = null)
{
	[GeneratedRegex(@"\{(text|title|url|author|source|date|platform)\}")]
	private static partial Regex Tokens();

	public static bool ValidName(string? name)
	{
		return name is { Length: > 0 and <= 64 } && Regex.IsMatch(name, @"\A[a-z0-9]+(-[a-z0-9]+)*\z");
	}

	public static bool ValidCatalog(Dictionary<string, PublishingTemplate>? templates)
	{
		return templates is not null && templates.All(p => ValidName(p.Key) && p.Value is not null && p.Value.Validate() is null)
			&& JsonSerializer.Serialize(templates).Length <= 30000;
	}

	public string? Validate()
	{
		if (Default is null && Bluesky is null && Mastodon is null && LinkedIn is null)
		{
			return "Supply default content or a platform override.";
		}
		foreach (var content in new[] { Default, Bluesky, Mastodon, LinkedIn }.OfType<PlatformContent>())
		{
			if (content.Text is { } text && (string.IsNullOrWhiteSpace(text) || text.Length > 3000 ||
				Tokens().Replace(text, "").IndexOfAny(['{', '}']) >= 0))
			{
				return "Use up to 3000 characters and supported template placeholders.";
			}
			if (content.Hashtags is { } tags && (tags.Length > 30 || tags.Any(t => string.IsNullOrWhiteSpace(t) || t.Length > 100)))
			{
				return "Use up to 30 nonempty hashtags of at most 100 characters.";
			}
			if (content.Images is { } images && (images.Length > 4 || images.Any(i => i is null ||
				!Uri.TryCreate(i.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo.Length > 0 ||
				string.IsNullOrWhiteSpace(i.AltText) || i.AltText.Length > 1000)))
			{
				return "Use up to four HTTPS images with alt text.";
			}
		}
		return null;
	}

	public SocialPost Render(SocialPost post, string platform)
	{
		var content = platform.ToLowerInvariant() switch
		{
			"bluesky" => Bluesky, "mastodon" => Mastodon, "linkedin" => LinkedIn, _ => null
		};
		var pattern = content?.Text ?? Default?.Text ?? "{text}";
		var fields = post.Fields;
		var text = Tokens().Replace(pattern, m => m.Groups[1].Value switch
		{
			"text" => post.Text, "platform" => platform, "source" => post.Source,
			"title" => fields?.Title ?? post.Text, "url" => fields?.Url ?? "", "author" => fields?.Author ?? "",
			"date" => (fields?.Date ?? DateTimeOffset.UtcNow).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
			_ => ""
		}).Trim();
		var images = content?.Images ?? Default?.Images;
		return post with
		{
			Template = null,
			Text = string.IsNullOrEmpty(text) ? post.Text : text,
			TargetPlatforms = [platform],
			Hashtags = content?.Hashtags ?? Default?.Hashtags ?? post.Hashtags,
			Images = images is null ? post.Images : [],
			ImageUrls = images ?? post.ImageUrls
		};
	}
}
