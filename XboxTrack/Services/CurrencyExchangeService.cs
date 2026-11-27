using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace XboxTrack.Services;

public class CurrencyExchangeService(HttpClient httpClient) : ICurrencyExchangeService
{
    // fawazahmed0/currency-api starts publishing daily snapshots on 2024-03-02
    private static readonly DateTime FawazMinDate = new(2024, 3, 2);

    private readonly ConcurrentDictionary<string, Task<Dictionary<string, double>?>> _dateRatesCache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _throttle = new(6, 6);

    public async Task<double?> GetUsdRateAsync(string currencyCode, DateTime date, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(currencyCode))
        {
            return null;
        }

        if (string.Equals(currencyCode, "USD", StringComparison.OrdinalIgnoreCase))
        {
            return 1.0;
        }

        if (date == default)
        {
            return null;
        }

        var effectiveDate = date.Date > DateTime.UtcNow.Date ? DateTime.UtcNow.Date : date.Date;
        var dateKey = effectiveDate.ToString("yyyy-MM-dd");

        var ratesTask = _dateRatesCache.GetOrAdd(dateKey, _ => FetchRatesForDateAsync(effectiveDate, ct));
        var rates = await ratesTask;

        if (rates is not null &&
            rates.TryGetValue(currencyCode.Trim(), out var rate) &&
            rate > 0)
        {
            return rate;
        }

        return null;
    }

    private async Task<Dictionary<string, double>?> FetchRatesForDateAsync(DateTime date, CancellationToken ct)
    {
        await _throttle.WaitAsync(ct);
        try
        {
            var dateKey = date.ToString("yyyy-MM-dd");

            if (date >= FawazMinDate)
            {
                var urls = new[]
                {
                    $"https://cdn.jsdelivr.net/npm/@fawazahmed0/currency-api@{dateKey}/v1/currencies/usd.min.json",
                    $"https://{dateKey}.currency-api.pages.dev/v1/currencies/usd.min.json"
                };

                foreach (var url in urls)
                {
                    try
                    {
                        using var response = await httpClient.GetAsync(url, ct);
                        if (!response.IsSuccessStatusCode)
                        {
                            continue;
                        }

                        var payload = await response.Content.ReadFromJsonAsync<FawazCurrencyApiResponse>(cancellationToken: ct);
                        if (payload?.Usd is { Count: > 0 })
                        {
                            return new Dictionary<string, double>(payload.Usd, StringComparer.OrdinalIgnoreCase);
                        }
                    }
                    catch
                    {
                        // Try mirror or fallback
                    }
                }
            }
            else
            {
                // Pre-2024-03-02: use Frankfurter (1999+) to avoid 404s on fawazahmed0
                try
                {
                    using var response = await httpClient.GetAsync($"https://api.frankfurter.dev/v1/{dateKey}?base=USD", ct);
                    if (response.IsSuccessStatusCode)
                    {
                        var payload = await response.Content.ReadFromJsonAsync<FrankfurterResponse>(cancellationToken: ct);
                        if (payload?.Rates is { Count: > 0 })
                        {
                            return new Dictionary<string, double>(payload.Rates, StringComparer.OrdinalIgnoreCase);
                        }
                    }
                }
                catch
                {
                    // Fall back to countryData.json
                }
            }

            return null;
        }
        finally
        {
            _throttle.Release();
        }
    }

    private sealed class FawazCurrencyApiResponse
    {
        [JsonPropertyName("usd")]
        public Dictionary<string, double>? Usd { get; set; }
    }

    private sealed class FrankfurterResponse
    {
        [JsonPropertyName("rates")]
        public Dictionary<string, double>? Rates { get; set; }
    }
}
