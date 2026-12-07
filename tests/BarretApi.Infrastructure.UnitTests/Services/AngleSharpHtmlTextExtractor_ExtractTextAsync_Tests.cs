using System.Net;
using System.Text;
using BarretApi.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace BarretApi.Infrastructure.UnitTests.Services;

public sealed class AngleSharpHtmlTextExtractor_ExtractTextAsync_Tests
{
    [Fact]
    public async Task SeparatesWordsFromAdjacentElements_GivenNoWhitespaceBetweenTags()
    {
        var sut = CreateSut("<html><body><ul><li>Home</li><li>About</li></ul><p>Hello</p><p>World</p></body></html>");

        var text = await sut.ExtractTextAsync("https://example.com/");

        text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ShouldBe(["Home", "About", "Hello", "World"]);
    }

    [Fact]
    public async Task ExcludesScriptAndStyleText_GivenPageWithScripts()
    {
        var sut = CreateSut("<html><body><script>var x = 1;</script><style>p{}</style><p>Visible</p></body></html>");

        var text = await sut.ExtractTextAsync("https://example.com/");

        text.ShouldBe("Visible");
    }

    private static AngleSharpHtmlTextExtractor CreateSut(string html)
    {
        var client = new HttpClient(new StaticHtmlHandler(html));
        return new AngleSharpHtmlTextExtractor(client, NullLogger<AngleSharpHtmlTextExtractor>.Instance);
    }

    private sealed class StaticHtmlHandler(string html) : HttpMessageHandler
    {
        private readonly string _html = html;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_html, Encoding.UTF8, "text/html")
            });
        }
    }
}
