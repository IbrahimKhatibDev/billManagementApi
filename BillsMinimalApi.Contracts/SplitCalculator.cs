namespace BillsMinimalApi.Contracts;

/// <summary>Splits a monetary amount evenly in integer cents with exact sum preservation.</summary>
public static class SplitCalculator
{
    /// <summary>
    /// Divides <paramref name="amount"/> evenly across the deduplicated
    /// <paramref name="participantIds"/>, ordered deterministically by
    /// <see cref="StringComparer.Ordinal"/>. Positive or negative odd cents go to
    /// the first <c>|remainder|</c> participants so shares always sum to the
    /// rounded cent total.
    /// </summary>
    public static IReadOnlyDictionary<string, decimal> Divide(
        decimal amount,
        IReadOnlyList<string> participantIds)
    {
        ArgumentNullException.ThrowIfNull(participantIds);

        var sorted = participantIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

        if (sorted.Length == 0)
        {
            throw new ArgumentException(SpaceMessages.EmptySplit, nameof(participantIds));
        }

        long totalCents = (long)decimal.Round(amount * 100m, 0, MidpointRounding.AwayFromZero);
        int n = sorted.Length;
        long baseCents = totalCents / n;
        long remainder = totalCents - baseCents * n;
        int extraCount = (int)Math.Abs(remainder);
        int sign = Math.Sign(remainder);

        var shares = new Dictionary<string, decimal>(n, StringComparer.Ordinal);
        for (int i = 0; i < n; i++)
        {
            long cents = baseCents + (i < extraCount ? sign : 0);
            shares[sorted[i]] = cents / 100m;
        }

        return shares;
    }
}

/// <summary>Minimal expense projection required to compute space net balances.</summary>
public sealed record SplitExpenseEntry(string PaidByUserId, decimal Total, IReadOnlyList<string> SplitUserIds);

/// <summary>Minimal settlement projection required to compute space net balances.</summary>
public sealed record SettlementEntry(string FromUserId, string ToUserId, decimal Amount);

/// <summary>Computes per-member net balances across expenses, refunds, and settlements.</summary>
public static class BalanceCalculator
{
    /// <summary>
    /// Returns net balances for every <paramref name="memberIds"/> entry (starting
    /// at <c>0.00m</c>) plus any historical participant referenced by
    /// <paramref name="expenses"/> or <paramref name="settlements"/>. Positive
    /// means owed money; negative means owes money; values always sum to zero.
    /// </summary>
    public static IReadOnlyDictionary<string, decimal> Compute(
        IEnumerable<string> memberIds,
        IEnumerable<SplitExpenseEntry> expenses,
        IEnumerable<SettlementEntry> settlements)
    {
        ArgumentNullException.ThrowIfNull(memberIds);
        ArgumentNullException.ThrowIfNull(expenses);
        ArgumentNullException.ThrowIfNull(settlements);

        var net = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var memberId in memberIds)
        {
            if (!string.IsNullOrWhiteSpace(memberId))
            {
                net.TryAdd(memberId, 0.00m);
            }
        }

        foreach (var expense in expenses)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(expense.PaidByUserId);
            var shares = SplitCalculator.Divide(expense.Total, expense.SplitUserIds);
            decimal roundedTotal = decimal.Round(expense.Total, 2, MidpointRounding.AwayFromZero);
            Add(net, expense.PaidByUserId, roundedTotal);
            foreach (var (userId, share) in shares)
            {
                Add(net, userId, -share);
            }
        }

        foreach (var settlement in settlements)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(settlement.FromUserId);
            ArgumentException.ThrowIfNullOrWhiteSpace(settlement.ToUserId);
            decimal amount = decimal.Round(settlement.Amount, 2, MidpointRounding.AwayFromZero);
            if (amount <= 0m)
            {
                continue;
            }

            Add(net, settlement.FromUserId, amount);
            Add(net, settlement.ToUserId, -amount);
        }

        return net;
    }

    private static void Add(Dictionary<string, decimal> net, string userId, decimal delta)
    {
        net[userId] = net.GetValueOrDefault(userId) + delta;
    }
}

/// <summary>Suggested payment between a debtor and creditor to settle balances.</summary>
public sealed record SuggestedTransfer(string FromUserId, string ToUserId, decimal Amount);

/// <summary>Generates deterministic greedy fewest-payment suggestions from net balances.</summary>
public static class SettlementPlanner
{
    /// <summary>
    /// Matches the largest current debtor with the largest current creditor
    /// until balances settle, breaking ties deterministically by
    /// <see cref="StringComparer.Ordinal"/> on user ID.
    /// </summary>
    public static IReadOnlyList<SuggestedTransfer> Suggest(IReadOnlyDictionary<string, decimal> netBalances)
    {
        ArgumentNullException.ThrowIfNull(netBalances);

        var debtors = new List<(string UserId, long Cents)>();
        var creditors = new List<(string UserId, long Cents)>();

        foreach (var (userId, balance) in netBalances)
        {
            long cents = (long)decimal.Round(balance * 100m, 0, MidpointRounding.AwayFromZero);
            if (cents < 0)
            {
                debtors.Add((userId, -cents));
            }
            else if (cents > 0)
            {
                creditors.Add((userId, cents));
            }
        }

        debtors.Sort(CompareBuckets);
        creditors.Sort(CompareBuckets);

        var transfers = new List<SuggestedTransfer>();
        while (debtors.Count > 0 && creditors.Count > 0)
        {
            var debtor = debtors[0];
            var creditor = creditors[0];
            long transferCents = Math.Min(debtor.Cents, creditor.Cents);

            transfers.Add(new SuggestedTransfer(debtor.UserId, creditor.UserId, transferCents / 100m));

            ReduceHead(debtors, transferCents);
            ReduceHead(creditors, transferCents);
        }

        return transfers;
    }

    private static int CompareBuckets((string UserId, long Cents) a, (string UserId, long Cents) b)
    {
        int byAmount = b.Cents.CompareTo(a.Cents);
        return byAmount != 0 ? byAmount : StringComparer.Ordinal.Compare(a.UserId, b.UserId);
    }

    private static void ReduceHead(List<(string UserId, long Cents)> list, long amount)
    {
        long remaining = list[0].Cents - amount;
        if (remaining == 0)
        {
            list.RemoveAt(0);
            return;
        }

        list[0] = (list[0].UserId, remaining);
        list.Sort(CompareBuckets);
    }
}
