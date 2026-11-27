namespace XboxTrack.Services;

public interface ICurrencyExchangeService
{
    Task<double?> GetUsdRateAsync(string currencyCode, DateTime date, CancellationToken ct = default);
}
