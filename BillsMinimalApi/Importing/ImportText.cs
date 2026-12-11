using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Importing;

/// <summary>What the import makes of a row's description: words to match,
/// a store name, the key it learns by, and its fingerprint.</summary>
public static class ImportText
{
    public const int MaxKeyLength = 60;

    private static readonly HashSet<string> Provinces = new(StringComparer.Ordinal)
    {
        "AB", "BC", "MB", "NB", "NL", "NS", "NT", "NU", "ON", "PE", "QC", "SK", "YT",
    };

    /// <summary>Upper case, accents dropped: "Café" is "CAFE".</summary>
    public static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var kept = new StringBuilder(decomposed.Length);

        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                kept.Append(c);
            }
        }

        return kept.ToString().ToUpperInvariant();
    }

    /// <summary>Runs of whitespace as one space, trimmed.</summary>
    public static string Collapse(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The description as fingerprints and occurrences count it:
    /// upper case, whitespace collapsed.</summary>
    public static string Normalize(string description) => Collapse(description).ToUpperInvariant();

    /// <summary>The runs of letters and digits, folded.</summary>
    public static IReadOnlyList<string> Words(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();

        foreach (var c in Fold(text))
        {
            if (char.IsLetterOrDigit(c))
            {
                word.Append(c);
            }
            else if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }

        if (word.Length > 0)
        {
            words.Add(word.ToString());
        }

        return words;
    }

    /// <summary>The phrase's words appear as whole words, in order: "THANK YOU".</summary>
    public static bool HasPhrase(IReadOnlyList<string> words, string phrase)
    {
        var wanted = phrase.Split(' ');

        for (var i = 0; i + wanted.Length <= words.Count; i++)
        {
            var match = true;

            for (var j = 0; j < wanted.Length && match; j++)
            {
                match = words[i + j] == wanted[j];
            }

            if (match)
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasAny(IReadOnlyList<string> words, IEnumerable<string> phrases) =>
        phrases.Any(phrase => HasPhrase(words, phrase));

    /// <summary>A word of at least three letters, digits removed, appears in both.</summary>
    public static bool SharesWord(string a, string b) => Significant(a).Overlaps(Significant(b));

    private static HashSet<string> Significant(string text) =>
        Words(text)
            .Select(w => new string(w.Where(c => !char.IsAsciiDigit(c)).ToArray()))
            .Where(w => w.Length >= 3)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// What a row learns by: the first two words, upper case, accents and
    /// digits dropped. "TIM HORTONS #1234 TORONTO ON" and the store name
    /// "Tim Hortons" are both "TIM HORTONS".
    /// </summary>
    public static string Key(string text)
    {
        var words = new List<string>(2);
        var word = new StringBuilder();

        foreach (var c in Fold(text))
        {
            if (char.IsAsciiDigit(c))
            {
                continue;
            }

            if (char.IsLetter(c))
            {
                word.Append(c);
                continue;
            }

            if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();

                if (words.Count == 2)
                {
                    break;
                }
            }
        }

        if (word.Length > 0 && words.Count < 2)
        {
            words.Add(word.ToString());
        }

        var key = string.Join(' ', words);
        return key.Length > MaxKeyLength ? key[..MaxKeyLength] : key;
    }

    /// <summary>
    /// The store name for a new row: words that are only digits, or "#" and
    /// digits, removed; a trailing province or territory code removed; each word
    /// capitalised with the rest lower case; cut at 255 characters.
    /// "LOBLAWS 1029 TORONTO ON" is "Loblaws Toronto".
    /// </summary>
    public static string StoreName(string description)
    {
        var words = description
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !IsNumber(w))
            .ToList();

        if (words.Count > 1 && Provinces.Contains(words[^1].ToUpperInvariant()))
        {
            words.RemoveAt(words.Count - 1);
        }

        var name = words.Count == 0 ? Collapse(description) : string.Join(' ', words.Select(Capitalise));

        return name.Length > ImportLimits.MaxStoreNameLength
            ? name[..ImportLimits.MaxStoreNameLength].TrimEnd()
            : name;
    }

    /// <summary>
    /// What makes two rows the same row: <c>{date:yyyy-MM-dd}|{amount:0.00}|{normalized
    /// description}</c> in the invariant culture. The occurrence counts rows with
    /// the same key; the fingerprint is made from key and occurrence, so the
    /// format lives here only.
    /// </summary>
    public static string RowKey(DateTime date, decimal amount, string description) =>
        string.Create(CultureInfo.InvariantCulture, $"{date:yyyy-MM-dd}|{amount:0.00}|{Normalize(description)}");

    /// <summary>
    /// SHA-256, as lowercase hex, of <c>{<see cref="RowKey"/>}|{occurrence}</c>
    /// in the invariant culture. Unique per account, so a row already imported
    /// is known in any later file that covers its day.
    /// </summary>
    public static string Fingerprint(DateTime date, decimal amount, string description, int occurrence)
    {
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"{RowKey(date, amount, description)}|{occurrence}");

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static bool IsNumber(string word) =>
        word.All(char.IsAsciiDigit) || (word.Length > 1 && word[0] == '#' && word[1..].All(char.IsAsciiDigit));

    private static string Capitalise(string word) =>
        char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant();
}
