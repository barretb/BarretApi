using System.Xml;
using BarretApi.Infrastructure.Nasa;
using Shouldly;

namespace BarretApi.Infrastructure.UnitTests.Nasa;

public sealed class EarthObservatoryReader_Parse_Tests
{
	private const string Feed = """
		<rss xmlns:apod="https://science.nasa.gov/apod/"xmlns:media="http://search.yahoo.com/mrss/"
		     xmlns:content="http://purl.org/rss/1.0/modules/content/">
		  <channel>
		    <item><title>Other</title><link>https://science.nasa.gov/mars/</link>
		      <pubDate>Thu, 10 Dec 2026 12:00:00 GMT</pubDate>
		      <media:content url="https://science.nasa.gov/mars.jpg"/></item>
		    <item><title>Ice</title><link>https://science.nasa.gov/earth/earth-observatory/ice/</link>
		      <pubDate>Wed, 09 Dec 2026 12:00:00 GMT</pubDate>
		      <description><![CDATA[<p>Frozen &amp; blue</p>]]></description>
		      <content:encoded><![CDATA[<img src="https://assets.science.nasa.gov/ice.jpg" alt="Glacier">]]></content:encoded>
		    </item>
		  </channel>
		</rss>
		""";

	[Fact]
	public void SelectsEarthImageAndAltText_GivenMixedFeedWithJoinedNamespaces()
	{
		var item = EarthObservatoryReader.Parse(Feed);

		item.Title.ShouldBe("Ice");
		item.Image.AltText.ShouldBe("Glacier");
		item.Summary.ShouldBe("Frozen & blue");
	}

	[Fact]
	public void RejectsExternalHost_GivenUntrustedImage()
	{
		Should.Throw<InvalidDataException>(() => EarthObservatoryReader.Parse(
			Feed.Replace("assets.science.nasa.gov", "assets.science.nasa.gov.example.com")));
	}

	[Fact]
	public void RejectsDtd_GivenDocumentType()
	{
		Should.Throw<XmlException>(() => EarthObservatoryReader.Parse("<!DOCTYPE rss>" + Feed));
	}
}
