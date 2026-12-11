namespace BillsMinimalApi.Data;

/// <summary>
/// Records an expense for every paid bill that has none. The AddExpenses
/// migration runs it once, so bills paid before the ledger existed count as
/// spending too.
/// <para>
/// Dated the bill's due date, because nothing recorded when it was actually
/// paid. Safe to run again — the NOT EXISTS skips bills already recorded, which
/// is also what lets the tests run it against arranged data.
/// </para>
/// <para>
/// Referenced by a migration. A migration is a snapshot, so this must not change
/// after it ships: a later fix belongs in a new migration with its own SQL.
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
