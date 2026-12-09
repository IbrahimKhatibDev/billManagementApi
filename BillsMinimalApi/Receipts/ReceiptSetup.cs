namespace BillsMinimalApi.Receipts;

public static class ReceiptSetup
{
    /// <summary>Registers whatever reads receipts.</summary>
    public static IServiceCollection AddReceiptReading(this IServiceCollection services)
    {
        services.AddSingleton<IReceiptReader, UnconfiguredReceiptReader>();

        return services;
    }
}
