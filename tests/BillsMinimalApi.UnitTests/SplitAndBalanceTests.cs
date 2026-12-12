using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

public sealed class SplitAndBalanceTests
{
    [Fact]
    public void Divide_handles_odd_cents_for_purchases_and_refunds_with_exact_sum()
    {
        var purchase = SplitCalculator.Divide(100.00m, ["u2", "u1", "u3"]);
        Assert.Equal(3, purchase.Count);
        Assert.Equal(33.34m, purchase["u1"]);
        Assert.Equal(33.33m, purchase["u2"]);
        Assert.Equal(33.33m, purchase["u3"]);
        Assert.Equal(100.00m, purchase.Values.Sum());

        var refund = SplitCalculator.Divide(-100.00m, ["u2", "u1", "u3"]);
        Assert.Equal(3, refund.Count);
        Assert.Equal(-33.34m, refund["u1"]);
        Assert.Equal(-33.33m, refund["u2"]);
        Assert.Equal(-33.33m, refund["u3"]);
        Assert.Equal(-100.00m, refund.Values.Sum());

        var penny = SplitCalculator.Divide(0.01m, ["u3", "u1", "u2"]);
        Assert.Equal(0.01m, penny["u1"]);
        Assert.Equal(0.00m, penny["u2"]);
        Assert.Equal(0.00m, penny["u3"]);
        Assert.Equal(0.01m, penny.Values.Sum());

        var negativePenny = SplitCalculator.Divide(-0.01m, ["u3", "u1", "u2"]);
        Assert.Equal(-0.01m, negativePenny["u1"]);
        Assert.Equal(0.00m, negativePenny["u2"]);
        Assert.Equal(0.00m, negativePenny["u3"]);
        Assert.Equal(-0.01m, negativePenny.Values.Sum());

        var deduped = SplitCalculator.Divide(10.00m, ["u2", "u1", "u2", "u1"]);
        Assert.Equal(2, deduped.Count);
        Assert.Equal(5.00m, deduped["u1"]);
        Assert.Equal(5.00m, deduped["u2"]);
    }

    [Fact]
    public void Divide_throws_when_participants_are_empty()
    {
        Assert.Throws<ArgumentException>(() => SplitCalculator.Divide(10.00m, []));
        Assert.Throws<ArgumentException>(() => SplitCalculator.Divide(10.00m, ["", "   "]));
    }

    [Fact]
    public void BalanceCalculator_throws_when_user_ids_are_null_or_whitespace()
    {
        Assert.ThrowsAny<ArgumentException>(() => BalanceCalculator.Compute(
            ["u1"],
            [new SplitExpenseEntry("", 10.00m, ["u1"])],
            []));
        Assert.ThrowsAny<ArgumentException>(() => BalanceCalculator.Compute(
            ["u1"],
            [new SplitExpenseEntry("   ", 10.00m, ["u1"])],
            []));
        Assert.ThrowsAny<ArgumentException>(() => BalanceCalculator.Compute(
            ["u1", "u2"],
            [],
            [new SettlementEntry("", "u2", 10.00m)]));
        Assert.ThrowsAny<ArgumentException>(() => BalanceCalculator.Compute(
            ["u1", "u2"],
            [],
            [new SettlementEntry("u1", "   ", 10.00m)]));
    }

    [Fact]
    public void BalanceCalculator_computes_net_balances_across_expenses_refunds_and_settlements_summing_to_zero()
    {
        string[] members = ["sam", "alex", "jo", "pat"];
        SplitExpenseEntry[] expenses =
        [
            // Sam pays $100.00 split among sam, alex, jo -> sam +100 - 33.33 = +66.67; alex -33.34; jo -33.33
            new("sam", 100.00m, ["sam", "alex", "jo"]),
            // Alex gets a -$10.00 refund split between alex and jo -> alex -10 + 5 = -5; jo +5
            new("alex", -10.00m, ["alex", "jo"]),
        ];
        SettlementEntry[] settlements =
        [
            // Jo pays Sam $20.00 -> jo +20, sam -20
            new("jo", "sam", 20.00m),
        ];

        var net = BalanceCalculator.Compute(members, expenses, settlements);

        Assert.Equal(4, net.Count);
        Assert.Equal(46.67m, net["sam"]);
        Assert.Equal(-38.34m, net["alex"]);
        Assert.Equal(-8.33m, net["jo"]);
        Assert.Equal(0.00m, net["pat"]);
        Assert.Equal(0.00m, net.Values.Sum());
    }

    [Fact]
    public void BalanceCalculator_handles_payer_not_in_split()
    {
        var net = BalanceCalculator.Compute(
            ["sam", "alex"],
            [new SplitExpenseEntry("sam", 60.00m, ["alex"])],
            []);

        Assert.Equal(60.00m, net["sam"]);
        Assert.Equal(-60.00m, net["alex"]);
        Assert.Equal(0.00m, net.Values.Sum());
    }

    [Fact]
    public void BalanceCalculator_includes_non_member_users_from_historical_entries()
    {
        var net = BalanceCalculator.Compute(
            ["sam"],
            [new SplitExpenseEntry("former", 30.00m, ["sam", "former"])],
            [new SettlementEntry("sam", "former", 15.00m)]);

        Assert.Equal(0.00m, net["sam"]);
        Assert.Equal(0.00m, net["former"]);
        Assert.Equal(0.00m, net.Values.Sum());
    }

    [Fact]
    public void SettlementPlanner_suggests_fewest_payments_and_returns_empty_when_settled()
    {
        // All settled -> empty
        var settled = SettlementPlanner.Suggest(new Dictionary<string, decimal>
        {
            ["u1"] = 0.00m,
            ["u2"] = 0.00m,
        });
        Assert.Empty(settled);

        // 3-person case
        var threeWayNet = new Dictionary<string, decimal>
        {
            ["sam"] = 80.00m,
            ["alex"] = -50.00m,
            ["jo"] = -30.00m,
        };
        var threeWayPlan = SettlementPlanner.Suggest(threeWayNet);
        Assert.Equal(2, threeWayPlan.Count);
        Assert.Equal(new SuggestedTransfer("alex", "sam", 50.00m), threeWayPlan[0]);
        Assert.Equal(new SuggestedTransfer("jo", "sam", 30.00m), threeWayPlan[1]);
        AssertTransfersZeroOut(threeWayNet, threeWayPlan);

        // 4-person case where re-ordering after partial reduction matters + tie-break determinism
        var fourWayNet = new Dictionary<string, decimal>
        {
            ["d2"] = -30.00m,
            ["d1"] = -30.00m,
            ["c2"] = 20.00m,
            ["c1"] = 40.00m,
        };
        var fourWayPlan = SettlementPlanner.Suggest(fourWayNet);
        Assert.True(fourWayPlan.Count <= 3);
        Assert.All(fourWayPlan, t => Assert.True(t.Amount > 0m));
        // Ties broken by UserId Ordinal ascending: d1 before d2, c1 before c2
        Assert.Equal(new SuggestedTransfer("d1", "c1", 30.00m), fourWayPlan[0]);
        Assert.Equal(new SuggestedTransfer("d2", "c2", 20.00m), fourWayPlan[1]);
        Assert.Equal(new SuggestedTransfer("d2", "c1", 10.00m), fourWayPlan[2]);
        AssertTransfersZeroOut(fourWayNet, fourWayPlan);
    }

    [Fact]
    public void Balance_dtos_and_bill_repeat_payer_fields_work_as_expected()
    {
        var now = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);
        var member = new MemberBalanceDto("u1", "Sam", "sam@example.com", 40.00m);
        var suggestion = new SuggestedSettlementDto("u2", "Alex", "u1", "Sam", 40.00m);
        var settlement = new SettlementDto(9, "u2", "Alex", "u1", "Sam", 25.00m, now, "e-transfer", false);
        var response = new BalancesResponse([member], [suggestion], [settlement]);
        var request = new CreateSettlementRequest("u2", "u1", 40.00m, now, "Venmo");

        Assert.Single(response.Members);
        Assert.Single(response.Suggestions);
        Assert.Single(response.Settlements);
        Assert.Equal("e-transfer", response.Settlements[0].Note);
        Assert.Equal("Venmo", request.Note);

        var repeat = new BillRepeat
        {
            Unit = RepeatUnit.Month,
            Every = 1,
            PaysItself = true,
            PaidByUserId = "u1",
            PaidByName = "Sam",
        };
        var repeatReq = new RepeatRequest
        {
            Unit = RepeatUnit.Month,
            Every = 1,
            PaysItself = true,
            PaidByUserId = "u1",
        };
        Assert.Equal("u1", repeat.PaidByUserId);
        Assert.Equal("Sam", repeat.PaidByName);
        Assert.Equal("u1", repeatReq.PaidByUserId);
    }

    private static void AssertTransfersZeroOut(
        IReadOnlyDictionary<string, decimal> initialBalances,
        IReadOnlyList<SuggestedTransfer> transfers)
    {
        var balances = new Dictionary<string, decimal>(initialBalances, StringComparer.Ordinal);
        foreach (var t in transfers)
        {
            Assert.True(t.Amount > 0m);
            balances[t.FromUserId] += t.Amount;
            balances[t.ToUserId] -= t.Amount;
        }

        Assert.All(balances.Values, v => Assert.Equal(0.00m, v));
    }
}
