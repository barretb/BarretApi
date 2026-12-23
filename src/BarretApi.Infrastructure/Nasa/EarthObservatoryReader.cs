using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;

namespace BarretApi.Infrastructure.Nasa;

public sealed class EarthObservatoryReader(HttpClient client) : IEarthObservatoryReader
{
	private readonly HttpClient _client = client;
	private const string Feed = "https://science.nasa.gov/feed/earth-observatory/image-of-the-day";

	public async Task<EarthImage> LatestAsync(CancellationToken ct)
	{
		using var response = await _client.GetAsync(Feed, HttpCompletionOption.ResponseHeadersRead, ct);
		response.EnsureSuccessStatusCode();
		await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, ct);
		return Parse(await response.Content.ReadAsStringAsync(ct));
	}

	internal static EarthImage Parse(string xml)
	{
		// NASA sometimes omits the space between the apod and media namespaces.
		const string joined = "xmlns:apod=\"https://science.nasa.gov/apod/\"xmlns:media=";
		xml = xml.Replace(joined, "xmlns:apod=\"https://science.nasa.gov/apod/\" xmlns:media=", StringComparison.Ordinal);
		using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
		{
			DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8 * 1024 * 1024
		});
		var items = XDocument.Load(reader).Descendants("item");
		return items.Select(ParseItem).OfType<EarthImage>().OrderByDescending(i => i.Published).FirstOrDefault()
			?? throw new InvalidDataException("No Earth Observatory image was available.");
	}

	private static EarthImage? ParseItem(XElement item)
	{
		var title = item.Element("title")?.Value.Trim();
		if (string.IsNullOrWhiteSpace(title) ||
			!Uri.TryCreate(item.Element("link")?.Value, UriKind.Absolute, out var link) ||
			!link.AbsoluteUri.StartsWith("https://science.nasa.gov/earth/earth-observatory/", StringComparison.OrdinalIgnoreCase)
			|| !DateTimeOffset.TryParse(item.Element("pubDate")?.Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var published))
		{
			return null;
		}

		var parser = new HtmlParser();
		var content = item.Element(XName.Get("encoded", "http://purl.org/rss/1.0/modules/content/"))?.Value;
		using var document = parser.ParseDocument(content ?? "");
		var image = document.QuerySelectorAll("img[src]").FirstOrDefault(img => Allowed(img.GetAttribute("src")));
		var url = image?.GetAttribute("src") ?? item.Elements(XName.Get("content", "http://search.yahoo.com/mrss/"))
			.Select(e => e.Attribute("url")?.Value).FirstOrDefault(Allowed);
		if (url is null)
		{
			return null;
		}
		using var description = parser.ParseDocument(item.Element("description")?.Value ?? "");
		var summary = (description.QuerySelector("p") ?? description.Body)?.TextContent.Trim() ?? "";
		var alt = image?.GetAttribute("alt")?.Trim();
		return new(title, link.AbsoluteUri, summary, published.ToUniversalTime(),
			new ImageUrl { Url = url, AltText = string.IsNullOrWhiteSpace(alt) ? $"{title}. {summary}" : alt });
	}

	private static bool Allowed(string? url)
	{
		return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.UserInfo.Length == 0 &&
			uri.IsDefaultPort && uri.Host is "assets.science.nasa.gov" or "science.nasa.gov" or "eoimages.gsfc.nasa.gov";
	}
}
