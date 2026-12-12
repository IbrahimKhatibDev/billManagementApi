namespace BillsMinimalApi.Receipts;

/// <summary>
/// Evaluates whether a Tier 1 receipt read should escalate to Tier 2 based on
/// structural completeness and item arithmetic, without penalizing Canadian
/// receipts whose final total includes tax/tip above the item sum.
/// </summary>
public static class ReceiptReadQuality
{
    public static bool ShouldEscalate(ReceiptReaderResult first)
    {
        if (first.Reading is not { } reading)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(reading.Merchant)
            && reading.Total is null
            && (reading.Items is null || reading.Items.Count == 0)
            && !string.IsNullOrWhiteSpace(reading.Note))
        {
            return false;
        }

        if (reading.Total is null || string.IsNullOrWhiteSpace(reading.Merchant))
        {
            return true;
        }

        if (reading.Items is { Count: > 0 })
        {
            decimal sum = 0m;
            foreach (var item in reading.Items)
            {
                if (item.Amount is null)
                {
                    return true;
                }

                sum += item.Amount.Value;
            }

            if (sum > reading.Total.Value + 0.01m)
            {
                return true;
            }
        }

        return false;
    }
}
