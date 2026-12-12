namespace BillsMinimalApi.Data;

/// <summary>
/// Records an expense for every paid bill that has none, using the current
/// space-scoped schema (<c>SpaceId</c> and <c>PaidByUserId</c>).
/// <para>
/// Dated the bill's due date, because nothing recorded when it was actually
/// paid. Safe to run again — the NOT EXISTS skips bills already recorded, which
/// is also what lets the tests run it against arranged data.
/// </para>
/// <para>
/// The original <c>AddExpenses</c> migration inlines its own frozen pre-spaces
/// snapshot so historical migrations keep running unchanged.
/// </para>
/// </summary>
public static class ExpenseBackfill
{
    public const string Sql = """
        INSERT INTO "Expenses" ("SpaceId", "PaidByUserId", "Merchant", "Date", "Total", "Category", "Paid", "BillId", "Version", "CreateTime")
        SELECT b."SpaceId", b."PaidByUserId", b."PayeeName", b."DueDate", b."PaymentDue", b."Category", TRUE, b."Id", 1, now()
        FROM "Bills" AS b
        WHERE b."Paid"
          AND NOT b."IsCardPayment"
          AND b."PaidByUserId" IS NOT NULL
          AND NOT EXISTS (SELECT 1 FROM "Expenses" AS e WHERE e."BillId" = b."Id");
        """;
}
