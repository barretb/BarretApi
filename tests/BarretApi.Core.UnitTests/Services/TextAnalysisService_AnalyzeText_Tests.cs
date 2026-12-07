using BarretApi.Core.Services;
using Shouldly;

namespace BarretApi.Core.UnitTests.Services;

public sealed class TextAnalysisService_AnalyzeText_Tests
{
    private readonly TextAnalysisService _sut = new();

    [Theory]
    [InlineData("it's")]
    [InlineData("it’s")]
    [InlineData("I'm")]
    [InlineData("I’m")]
    [InlineData("There's")]
    [InlineData("there’s")]
    [InlineData("THE")]
    [InlineData("far")]
    [InlineData("especially")]
    [InlineData("went")]
    [InlineData("dont")]
    [InlineData("theyre")]
    public void ExcludesWord_GivenStopWordOrContractionVariant(string stopWord)
    {
        var text = $"{stopWord} kubernetes {stopWord} kubernetes {stopWord}";

        var result = _sut.AnalyzeText(text, 100);

        result.Select(w => w.Word).ShouldBe(["kubernetes"]);
    }

    [Fact]
    public void ExcludesStopWord_GivenInvisibleFormatCharacters()
    {
        var text = "the​ the­ ﻿the kubernetes";

        var result = _sut.AnalyzeText(text, 100);

        result.Select(w => w.Word).ShouldBe(["kubernetes"]);
    }

    [Fact]
    public void ExcludesStopWord_GivenSurroundingPunctuation()
    {
        var text = "“The” (went) far—especially... kubernetes!";

        var result = _sut.AnalyzeText(text, 100);

        result.Select(w => w.Word).ShouldBe(["kubernetes"]);
    }

    [Fact]
    public void CountsPossessiveWithBaseWord_GivenApostropheS()
    {
        var text = "Barret's blog. Barret’s posts. Barret wrote it.";

        var result = _sut.AnalyzeText(text, 100);

        result.ShouldContain(w => w.Word == "barret" && w.Count == 3);
    }

    [Fact]
    public void ExcludesNumbers_GivenNumericTokens()
    {
        var text = "2024 2024 12345 dotnet";

        var result = _sut.AnalyzeText(text, 100);

        result.Select(w => w.Word).ShouldBe(["dotnet"]);
    }

    [Fact]
    public void ReturnsWordsByFrequencyDescending_GivenMixedText()
    {
        var text = "Azure azure AZURE dotnet dotnet aspire";

        var result = _sut.AnalyzeText(text, 2);

        result.Count.ShouldBe(2);
        result[0].Word.ShouldBe("azure");
        result[0].Count.ShouldBe(3);
        result[1].Word.ShouldBe("dotnet");
        result[1].Count.ShouldBe(2);
    }

    [Fact]
    public void ReturnsEmpty_GivenOnlyStopWords()
    {
        var result = _sut.AnalyzeText("It's the thing I'm especially far from, there's that.", 100);

        result.ShouldBeEmpty();
    }
}
