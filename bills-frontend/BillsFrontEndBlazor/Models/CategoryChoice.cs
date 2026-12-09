using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Models
{
    /// <summary>
    /// What a category picker reports: a category, or "Credit card payment".
    /// The two are one choice in the list but two fields on a bill, so a card
    /// payment reports <see cref="SpendingCategory.Other"/> — the category a
    /// card payment is stored with.
    /// </summary>
    public readonly record struct CategoryChoice(SpendingCategory Category, bool IsCardPayment);
}
