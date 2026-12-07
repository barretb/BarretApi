using System.Text.RegularExpressions;
using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

/// <summary>
/// Processes raw text into ranked word frequencies by tokenizing, normalizing,
/// filtering stop words, counting occurrences, and returning the top N words.
/// </summary>
public sealed partial class TextAnalysisService
{
    private const int MinWordLength = 3;

    /// <summary>
    /// Analyzes the given text and returns the top words by frequency.
    /// </summary>
    /// <param name="text">The raw text to analyze.</param>
    /// <param name="maxWords">Maximum number of words to return.</param>
    /// <returns>A list of word frequencies sorted by count descending.</returns>
    public IReadOnlyList<WordFrequency> AnalyzeText(string text, int maxWords)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var wordCounts = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (Match match in WordPattern().Matches(Normalize(text)))
        {
            var word = NormalizeWord(match.Value);

            if (word is null)
            {
                continue;
            }

            wordCounts[word] = wordCounts.GetValueOrDefault(word) + 1;
        }

        return wordCounts
            .OrderByDescending(kvp => kvp.Value)
            .ThenBy(kvp => kvp.Key, StringComparer.Ordinal)
            .Take(maxWords)
            .Select(kvp => new WordFrequency(kvp.Key, kvp.Value))
            .ToList();
    }

    /// <summary>
    /// Lowercases the text, unifies apostrophe variants, and removes invisible
    /// format characters (zero-width spaces, soft hyphens, BOMs) that would
    /// otherwise prevent a token from matching the stop-word list.
    /// </summary>
    private static string Normalize(string text)
    {
        var withoutFormatChars = FormatCharPattern().Replace(text, string.Empty);
        return EnglishStopWords.NormalizeApostrophes(withoutFormatChars).ToLowerInvariant();
    }

    /// <summary>
    /// Returns the word to count, or null when the token should be skipped.
    /// </summary>
    private static string? NormalizeWord(string token)
    {
        if (EnglishStopWords.IsStopWord(token))
        {
            return null;
        }

        // Fold possessives ("barret's" -> "barret") so they count with the base word.
        var word = token.EndsWith("'s", StringComparison.Ordinal) ? token[..^2] : token;

        if (word.Length < MinWordLength || !word.Any(char.IsLetter) || EnglishStopWords.IsStopWord(word))
        {
            return null;
        }

        return word;
    }

    // A run of letters/digits, optionally joined by internal apostrophes ("it's", "o'clock").
    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+(?:'[\p{L}\p{M}\p{N}]+)*")]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"\p{Cf}+")]
    private static partial Regex FormatCharPattern();
}
