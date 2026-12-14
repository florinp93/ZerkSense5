using System.Collections.Concurrent;
using System.Globalization;

namespace ZerkSense5.Pricing;

sealed record PriceQuote(int SteamAppId, string Title, string Url, decimal? CurrentRetail, decimal? CurrentKeyshops,
    decimal? HistoricalRetail, decimal? HistoricalKeyshops, string Currency, DateTimeOffset FetchedAt)
{
    public decimal? Lowest => CurrentRetail is decimal r && CurrentKeyshops is decimal k ? Math.Min(r, k) : CurrentRetail ?? CurrentKeyshops;

    public bool HasAny => CurrentRetail != null || CurrentKeyshops != null;

    public string Text(decimal? value) => value is decimal v ? PriceFormat.Text(v, Currency) : "";
}

static class GgDeals
{
    public const string Attribution = "Prices by GG.deals";
    public const string Home = "https://gg.deals/";
}

static class PriceFormat
{
    static readonly ConcurrentDictionary<string, CultureInfo?> Cultures = new(StringComparer.OrdinalIgnoreCase);

    public static string Text(decimal value, string currency)
    {
        var culture = Cultures.GetOrAdd(currency, Find);
        return culture == null ? $"{value.ToString("0.00", CultureInfo.CurrentCulture)} {currency}" : value.ToString("C2", culture);
    }

    static CultureInfo? Find(string currency)
    {
        if (Matches(CultureInfo.CurrentCulture, currency)) return CultureInfo.CurrentCulture;
        var match = CultureInfo.GetCultures(CultureTypes.SpecificCultures).FirstOrDefault(c => Matches(c, currency));
        if (match == null) return null;
        var copy = (CultureInfo)CultureInfo.CurrentCulture.Clone();
        copy.NumberFormat.CurrencySymbol = match.NumberFormat.CurrencySymbol;
        copy.NumberFormat.CurrencyPositivePattern = match.NumberFormat.CurrencyPositivePattern;
        return copy;
    }

    static bool Matches(CultureInfo culture, string currency)
    {
        try
        {
            return !culture.IsNeutralCulture && culture.LCID != CultureInfo.InvariantCulture.LCID && new RegionInfo(culture.Name).ISOCurrencySymbol == currency;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
