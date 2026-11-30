using System.Globalization;
using XboxTrack.Models;

namespace XboxTrack.Helpers;

public static class BaseHelpers
{
    private static string CultureBaseOnCountry(string currCode, List<CountryData>? CountryData) =>
        CountryData?.FirstOrDefault(x => x.CurrencyCode == currCode)?.Culture ?? "en-US";

    public static double ParseAmount(string currCode, string amount, List<CountryData>? CountryData)
    {
        if (string.IsNullOrWhiteSpace(amount))
        {
            return 0;
        }

        var trimmed = amount.Trim();
        var culture = CultureBaseOnCountry(currCode, CountryData);
        var cultureInfo = CultureInfo.CreateSpecificCulture(culture);
        var normalized = NormalizeAmountString(trimmed, cultureInfo);

        if (double.TryParse(
                normalized,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out var number))
        {
            return Math.Round(number, 2);
        }

        throw new FormatException($"Invalid number format: '{amount}'.");
    }

    private static string NormalizeAmountString(string amount, CultureInfo cultureInfo)
    {
        var lastDot = amount.LastIndexOf('.');
        var lastComma = amount.LastIndexOf(',');

        if (lastDot >= 0 && lastComma >= 0)
        {
            return lastDot > lastComma
                ? amount.Replace(",", string.Empty)
                : amount.Replace(".", string.Empty).Replace(',', '.');
        }

        if (lastDot < 0 && lastComma < 0)
        {
            return amount;
        }

        var sep = lastDot >= 0 ? '.' : ',';
        var sepIndex = lastDot >= 0 ? lastDot : lastComma;
        var sepCount = amount.Count(c => c == sep);

        if (sepCount > 1)
        {
            return amount.Replace(sep.ToString(), string.Empty);
        }

        var decimalsLength = amount.Length - sepIndex - 1;
        if (decimalsLength != 3)
        {
            return sep == ',' ? amount.Replace(',', '.') : amount;
        }

        var sepText = sep.ToString();
        if (sepText == cultureInfo.NumberFormat.NumberGroupSeparator)
        {
            return amount.Replace(sepText, string.Empty);
        }

        if (sepText == cultureInfo.NumberFormat.NumberDecimalSeparator)
        {
            return sep == ',' ? amount.Replace(',', '.') : amount;
        }

        return amount.Replace(sepText, string.Empty);
    }
}
