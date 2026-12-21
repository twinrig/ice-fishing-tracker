namespace IceFishWeighIn.Core;

/// <summary>Raffle ticket pricing: 1 for $20, 3 for $40, 10 for $100. Bundles apply within one purchase,
/// and a custom quantity never costs more than a larger bundle (2 = $40, 4 = $60, 7..9 = $100).
/// Same formula as the database function private.raffle_price_dollars() and the web's rafflePriceDollars().</summary>
public static class RafflePricing
{
    public const string Note = "1 for $20 · 3 for $40 · 10 for $100";

    public static int PriceDollars(int q)
    {
        if (q < 1) return 0;
        int tens = q / 10, rem = q % 10;
        return tens * 100 + Math.Min(100, rem / 3 * 40 + rem % 3 * 20);
    }

    public static string Dollars(int d) => "$" + d.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("en-US"));
}
