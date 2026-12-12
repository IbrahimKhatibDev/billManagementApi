using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;
using Bogus;

namespace BillsMinimalApi.Data;

/// <summary>
/// Thirty made-up purchases over the last three months, for the demo account
/// only. The store names are invented on purpose — this is a demo, and nothing
/// in it should read as a real business's receipt.
/// </summary>
public static class DemoPurchases
{
    public const int Count = 30;

    private sealed record Store(string Name, SpendingCategory Category, string[] Items);

    private static readonly Store[] Stores =
    {
        new("Corner Grocery", SpendingCategory.Groceries,
            new[] { "Bananas", "Whole milk", "Sourdough", "Eggs, dozen", "Chicken thighs", "Spinach", "Cheddar", "Coffee beans" }),
        new("Green Market", SpendingCategory.Groceries,
            new[] { "Apples", "Oat milk", "Tortillas", "Black beans", "Tomatoes", "Rice" }),
        new("Taqueria Sol", SpendingCategory.Dining, new[] { "Burrito", "Chips & salsa", "Horchata" }),
        new("Bean & Leaf Cafe", SpendingCategory.Dining, new[] { "Latte", "Croissant" }),
        new("Fuel Stop", SpendingCategory.GasTransport, Array.Empty<string>()),
        new("City Rideshare", SpendingCategory.GasTransport, Array.Empty<string>()),
        new("MegaMart", SpendingCategory.Shopping, new[] { "Phone charger", "Socks", "Notebook", "Printer ink" }),
        new("Hardware Barn", SpendingCategory.Household, new[] { "Light bulbs", "Air filter", "Paint roller" }),
        new("Main St Pharmacy", SpendingCategory.Health, new[] { "Ibuprofen", "Vitamin D", "Bandages" }),
        new("Starlight Cinema", SpendingCategory.Entertainment, new[] { "Ticket", "Popcorn" }),
        new("Skyway Airlines", SpendingCategory.Travel, Array.Empty<string>()),
    };

    /// <summary>Sales tax on itemised receipts, so their totals sit above the
    /// sum of their lines the way real ones do.</summary>
    private const decimal TaxRate = 1.0825m;

    public static List<Expense> Generate(long spaceId, string paidByUserId, DateTime today, int seed = 20261208)
    {
        var random = new Randomizer(seed);
        var end = UtcDateTime.Normalize(today).Date;
        var purchases = new List<Expense>(Count);

        for (var i = 0; i < Count; i++)
        {
            var store = random.ArrayElement(Stores);

            var items = new List<ExpenseItem>();

            if (store.Items.Length > 0 && random.Bool(0.7f))
            {
                var names = random.Shuffle(store.Items)
                    .Take(random.Int(1, Math.Min(6, store.Items.Length)))
                    .ToList();

                for (var position = 0; position < names.Count; position++)
                {
                    items.Add(new ExpenseItem
                    {
                        Position = position,
                        Name = names[position],
                        Amount = Math.Round(random.Decimal(1.5m, 24m), 2),
                    });
                }
            }

            var total = items.Count > 0
                ? Math.Round(items.Sum(item => item.Amount) * TaxRate, 2)
                : Math.Round(random.Decimal(8m, 120m), 2);

            purchases.Add(new Expense
            {
                SpaceId = spaceId,
                PaidByUserId = paidByUserId,
                Merchant = store.Name,
                Date = end.AddDays(-random.Int(0, 89)),
                Total = total,
                Category = store.Category,

                // Every sixth one is still on a card, so the Pending figure and
                // the Pending chip have something to show.
                Paid = i % 6 != 0,
                Items = items,
            });
        }

        return purchases;
    }
}
