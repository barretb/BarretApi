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
		Func<ImageData>? generate = null;
		if (cards is not null && Uri.TryCreate(url, UriKind.Absolute, out var article) && !string.IsNullOrWhiteSpace(article.Host))
		{
			var headline = string.IsNullOrWhiteSpace(title) ? url : title;
			generate = () => cards.Generate(new SocialCardCommand(Clip(headline, SocialCardCommand.TextLimit),
				Attribution: Clip(article.Host, SocialCardCommand.AttributionLimit), Label: label));
		}
		if (Uri.TryCreate(hero, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
		{
			return new([], [new ImageUrl
			{
				Url = uri.ToString(), AltText = "blog post hero image", GenerateFallback = generate
			}]);
		}
		try
		{
			return new(generate is null ? [] : [generate()], []);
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
