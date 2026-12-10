namespace BillsFrontEndBlazor.Models
{
    /// <summary>How the app writes an amount that may be a refund.</summary>
    public static class Money
    {
        /// <summary>
        /// "$42.99", or "−$42.99" for a negative amount: a true minus sign
        /// (U+2212) before the symbol. "C" alone would write "-$42.99" with a
        /// hyphen, which reads as a dash in a list of prices.
        /// </summary>
        public static string Format(decimal amount) =>
            amount < 0 ? "−" + (-amount).ToString("C") : amount.ToString("C");
    }
}
