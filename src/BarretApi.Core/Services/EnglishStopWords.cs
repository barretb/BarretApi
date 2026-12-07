using System.Collections.Frozen;
using System.Text;

namespace BarretApi.Core.Services;

/// <summary>
/// Provides O(1) case-insensitive lookup for common English stop words, including
/// contractions (with or without the apostrophe) and low-signal filler words that
/// add noise to word clouds. Curly and other apostrophe variants are normalized
/// before lookup, so "it’s", "it's" and "its" all match.
/// </summary>
public static class EnglishStopWords
{
    private static readonly string[] BaseWords =
    [
        // Articles, determiners, quantifiers
        "a", "an", "the", "this", "that", "these", "those", "some", "any", "each", "every",
        "either", "neither", "all", "both", "few", "fewer", "many", "much", "more", "most",
        "less", "least", "several", "such", "other", "others", "another", "own", "same",
        "enough", "lot", "lots", "plenty", "whole", "certain", "various",

        // Pronouns
        "i", "me", "my", "mine", "myself", "we", "us", "our", "ours", "ourselves",
        "you", "your", "yours", "yourself", "yourselves", "he", "him", "his", "himself",
        "she", "her", "hers", "herself", "it", "its", "itself", "they", "them", "their",
        "theirs", "themselves", "one", "ones", "oneself", "who", "whom", "whose", "which",
        "what", "whatever", "whichever", "whoever", "whomever", "someone", "somebody",
        "something", "anyone", "anybody", "anything", "everyone", "everybody", "everything",
        "noone", "nobody", "nothing", "none", "thing", "things", "stuff",

        // Prepositions
        "about", "above", "across", "after", "against", "along", "alongside", "amid",
        "among", "amongst", "around", "as", "at", "before", "behind", "below", "beneath",
        "beside", "besides", "between", "beyond", "by", "despite", "down", "during",
        "except", "for", "from", "in", "inside", "into", "like", "near", "next", "of",
        "off", "on", "onto", "opposite", "out", "outside", "over", "past", "per", "plus",
        "round", "since", "than", "through", "throughout", "till", "to", "toward",
        "towards", "under", "underneath", "unlike", "until", "unto", "up", "upon", "via",
        "with", "within", "without", "versus", "vs",

        // Conjunctions
        "and", "but", "or", "nor", "so", "yet", "because", "although", "though", "unless",
        "whereas", "whether", "while", "whilst", "if", "once", "than", "then", "thus",
        "hence", "therefore", "however", "moreover", "furthermore", "nevertheless",
        "nonetheless", "otherwise", "meanwhile", "instead", "accordingly", "consequently",

        // Auxiliary, modal and very common verbs (all forms)
        "am", "is", "are", "was", "were", "be", "been", "being",
        "have", "has", "had", "having", "do", "does", "did", "doing", "done",
        "can", "cannot", "could", "may", "might", "must", "shall", "should", "will",
        "would", "ought", "need", "needs", "needed",
        "get", "gets", "got", "gotten", "getting", "go", "goes", "went", "gone", "going",
        "make", "makes", "made", "making", "take", "takes", "took", "taken", "taking",
        "come", "comes", "came", "coming", "give", "gives", "gave", "given", "giving",
        "put", "puts", "putting", "set", "sets", "keep", "keeps", "kept", "keeping",
        "let", "lets", "letting", "say", "says", "said", "saying", "tell", "tells", "told",
        "see", "sees", "saw", "seen", "seeing", "look", "looks", "looked", "looking",
        "seem", "seems", "seemed", "seeming", "know", "knows", "knew", "known", "knowing",
        "think", "thinks", "thought", "thinking", "want", "wants", "wanted", "wanting",
        "use", "uses", "used", "using", "find", "finds", "found", "try", "tries", "tried",
        "trying", "become", "becomes", "became", "mean", "means", "meant", "show", "shows",
        "showed", "shown", "ask", "asks", "asked", "feel", "feels", "felt", "leave",
        "leaves", "left", "call", "calls", "called", "begin", "begins", "began", "begun",
        "start", "starts", "started", "turn", "turns", "turned", "happen", "happens",
        "happened", "include", "includes", "included", "including", "provide", "provides",
        "provided", "allow", "allows", "allowed", "help", "helps", "helped", "work",
        "works", "worked", "like", "likes", "liked", "unlike",

        // Adverbs and low-signal filler
        "here", "there", "where", "when", "why", "how", "now", "then", "again", "also",
        "always", "never", "ever", "often", "sometimes", "usually", "already", "still",
        "soon", "later", "today", "yesterday", "tomorrow", "ago", "away", "back", "far",
        "further", "farther", "just", "only", "even", "very", "really", "quite", "rather",
        "too", "almost", "nearly", "pretty", "fairly", "especially", "particularly",
        "probably", "perhaps", "maybe", "possibly", "actually", "basically", "simply",
        "certainly", "definitely", "clearly", "obviously", "literally", "generally",
        "mostly", "mainly", "largely", "fully", "completely", "entirely", "totally",
        "absolutely", "exactly", "approximately", "roughly", "somewhat", "anyway",
        "anyways", "anyhow", "somehow", "somewhere", "anywhere", "everywhere", "nowhere",
        "elsewhere", "else", "indeed", "instead", "likely", "unlikely", "together",
        "apart", "alone", "ahead", "along", "forward", "yes", "no", "not", "okay", "ok",
        "well", "oh", "etc", "ie", "eg", "either", "whereby", "wherein", "whenever",
        "wherever", "thereby", "therein", "hereby", "upon", "able", "unable", "sure",

        // Generic adjectives, ordinals, small numbers, time words
        "new", "old", "good", "better", "best", "bad", "worse", "worst", "big", "bigger",
        "small", "smaller", "great", "little", "long", "longer", "short", "high", "low",
        "large", "real", "true", "full", "last", "first", "second", "third", "next",
        "early", "late", "recent", "recently", "different", "similar", "important",
        "possible", "general", "main", "major", "minor", "able", "easy", "hard", "kind",
        "sort", "type", "part", "parts", "way", "ways", "time", "times", "day", "days",
        "year", "years", "week", "weeks", "month", "months", "two", "three", "four",
        "five", "six", "seven", "eight", "nine", "ten", "hundred", "thousand", "million",
        "billion", "number", "lot", "bit", "right", "point", "case", "fact", "example",
        "end", "place", "people",

        // Web / page boilerplate
        "com", "net", "org", "www", "http", "https", "html", "click", "read", "share",
        "post", "posts", "posted", "page", "pages", "comment", "comments", "reply",
        "menu", "skip", "content", "home", "search", "login", "sign", "subscribe",
        "privacy", "cookie", "cookies", "copyright", "rights", "reserved",

        // Contractions
        "ain't", "aren't", "can't", "couldn't", "could've", "didn't", "doesn't", "don't",
        "hadn't", "hasn't", "haven't", "he'd", "he'll", "he's", "here's", "how'd", "how'll",
        "how's", "i'd", "i'll", "i'm", "i've", "isn't", "it'd", "it'll", "it's", "let's",
        "ma'am", "mightn't", "might've", "mustn't", "must've", "needn't", "o'clock",
        "oughtn't", "shan't", "she'd", "she'll", "she's", "should've", "shouldn't",
        "that'd", "that'll", "that's", "there'd", "there'll", "there're", "there's",
        "there've", "they'd", "they'll", "they're", "they've", "wasn't", "we'd", "we'll",
        "we're", "we've", "weren't", "what'd", "what'll", "what're", "what's", "what've",
        "when's", "where'd", "where's", "where've", "who'd", "who'll", "who're", "who's",
        "who've", "why'd", "why's", "won't", "would've", "wouldn't", "y'all", "you'd",
        "you'll", "you're", "you've", "'tis", "'twas", "gonna", "gotta", "wanna",
    ];

    private static readonly FrozenSet<string> Words = BuildWordSet();

    /// <summary>
    /// Returns true if the given word is a common English stop word. Matching is
    /// case-insensitive and treats typographic apostrophes (’ ‘ ʼ ` ´ ′) as a plain apostrophe.
    /// </summary>
    public static bool IsStopWord(string word)
    {
        if (string.IsNullOrEmpty(word))
        {
            return false;
        }

        return Words.Contains(NormalizeApostrophes(word));
    }

    /// <summary>
    /// Replaces typographic apostrophe variants with a plain ASCII apostrophe.
    /// </summary>
    public static string NormalizeApostrophes(string word)
    {
        if (word.AsSpan().IndexOfAny(ApostropheVariants) < 0)
        {
            return word;
        }

        var builder = new StringBuilder(word.Length);
        foreach (var c in word)
        {
            builder.Append(ApostropheVariants.Contains(c) ? '\'' : c);
        }

        return builder.ToString();
    }

    private const string ApostropheVariants = "’‘ʼ`´′＇‛";

    private static FrozenSet<string> BuildWordSet()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var word in BaseWords)
        {
            set.Add(word);

            // Also match contractions written without the apostrophe ("dont", "im", "theres").
            if (word.Contains('\''))
            {
                set.Add(word.Replace("'", string.Empty));
            }
        }

        return set.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }
}
