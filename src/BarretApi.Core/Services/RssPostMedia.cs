using System.Globalization;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using Microsoft.Extensions.Logging;

namespace BarretApi.Core.Services;

internal sealed record RssPostMedia(IReadOnlyList<ImageData> Images, IReadOnlyList<ImageUrl> Urls)
{
	public static RssPostMedia Create(string title, string url, string? hero, string label,
		ISocialCardGenerator? cards, ILogger logger)
	{
		if (Uri.TryCreate(hero, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
		{
			return new([], [new ImageUrl { Url = uri.ToString(), AltText = "blog post hero image" }]);
		}
		if (cards is null || !Uri.TryCreate(url, UriKind.Absolute, out var article) || string.IsNullOrWhiteSpace(article.Host))
		{
			return new([], []);
		}
		try
		{
			var headline = string.IsNullOrWhiteSpace(title) ? url : title;
			var command = new SocialCardCommand(Clip(headline, SocialCardCommand.TextLimit),
				Attribution: Clip(article.Host, SocialCardCommand.AttributionLimit), Label: label);
			return new([cards.Generate(command)], []);
		}
		catch (Exception ex)
		{
			logger.LogWarning(ex, "Could not generate an RSS fallback card. Continuing with text.");
			return new([], []);
		}
	}

	private static string Clip(string text, int limit)
	{
		if (text.Length <= limit)
		{
			return text;
		}
		var end = StringInfo.ParseCombiningCharacters(text).Last(index => index < limit);
		return text[..end] + "…";
	}
}
