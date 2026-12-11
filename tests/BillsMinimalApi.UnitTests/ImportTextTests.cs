using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BillsMinimalApi.Importing;

namespace BillsMinimalApi.UnitTests;

/// <summary>Words, store names, keys and fingerprints.</summary>
public sealed class ImportTextTests
{
    private static readonly DateTime December3 = new(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);

    private static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [Theory]
    [InlineData("LOBLAWS 1029 TORONTO ON", "Loblaws Toronto")]
    [InlineData("TIM HORTONS #1234 TORONTO ON", "Tim Hortons Toronto")]
    [InlineData("MÉTRO 123 MONTRÉAL QC", "Métro Montréal")]
    [InlineData("BILL PAYMENT ROGERS", "Bill Payment Rogers")]
    [InlineData("ON", "On")]
    [InlineData("12345", "12345")]
    public void Store_names_are_cleaned(string description, string expected) =>
        Assert.Equal(expected, ImportText.StoreName(description));

    [Fact]
    public void A_long_store_name_is_cut_at_255() =>
        Assert.Equal(255, ImportText.StoreName(string.Join(' ', Enumerable.Repeat("ABCDEFGHI", 40))).Length);

    [Theory]
    [InlineData("TIM HORTONS #1234 TORONTO ON", "TIM HORTONS")]
    [InlineData("Tim Hortons", "TIM HORTONS")]
    [InlineData("7-ELEVEN 123", "ELEVEN")]
    [InlineData("Café Olimpico", "CAFE OLIMPICO")]
    [InlineData("1234", "")]
    public void A_key_is_the_first_two_words_without_digits(string text, string expected) =>
        Assert.Equal(expected, ImportText.Key(text));

    [Fact]
    public void Words_match_whole_ignoring_case_and_accents()
    {
        var words = ImportText.Words("Paiement reçu - Merci");

        Assert.True(ImportText.HasAny(words, new[] { "MERCI" }));
        Assert.True(ImportText.HasAny(words, new[] { "RECU" }));
        Assert.False(ImportText.HasAny(words, new[] { "PAY" }));
        Assert.True(ImportText.HasAny(ImportText.Words("PAYMENT - THANK YOU"), new[] { "THANK YOU" }));
        Assert.False(ImportText.HasAny(ImportText.Words("THANKS YOU"), new[] { "THANK YOU" }));
    }

    [Theory]
    [InlineData("Rogers", "BILL PAYMENT ROGERS", true)]
    [InlineData("Corner Grocery", "CORNER STORE 12", true)]
    [InlineData("Shop 123", "SHOP456 TORONTO", true)]
    [InlineData("Rogers", "BELL CANADA", false)]
    [InlineData("A&W", "A&W #123", false)]
    public void Sharing_a_word_needs_three_letters(string a, string b, bool expected) =>
        Assert.Equal(expected, ImportText.SharesWord(a, b));

    [Fact]
    public void The_fingerprint_is_sha256_of_the_row_as_text() =>
        Assert.Equal(
            Hash("2026-12-03|4.35|TIM HORTONS #1234|2"),
            ImportText.Fingerprint(December3, 4.35m, "Tim  Hortons   #1234 ", 2));

    [Fact]
    public void The_amount_has_two_decimals_and_its_sign() =>
        Assert.Equal(Hash("2026-12-03|-42.90|REFUND|1"), ImportText.Fingerprint(December3, -42.9m, "refund", 1));

    [Fact]
    public void The_fingerprint_does_not_depend_on_the_culture()
    {
        var before = CultureInfo.CurrentCulture;

        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fr-CA");
            Assert.Equal(Hash("2026-12-03|4.35|COFFEE|1"), ImportText.Fingerprint(December3, 4.35m, "coffee", 1));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
