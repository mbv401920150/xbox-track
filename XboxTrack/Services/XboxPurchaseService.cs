using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using XboxTrack.Helpers;
using XboxTrack.Models;

namespace XboxTrack.Services;

public class XboxPurchaseService(ICurrencyExchangeService currencyExchangeService) : IXboxPurchaseService
{
    private const string CompactHistoryFileName = "xboxtrack-history.json";
    private static readonly string[] NonUniqueProductIds = ["12345", "NOPRODUCTID"];

    private List<CountryData>? CountryData { get; set; }
    private List<XboxPurchaseHistory> GeneralHistoryInfo { get; set; } = new();

    private void ReadHistoryItem(RootOrderObject historyItem, string userName)
    {
        historyItem.Orders?.ForEach(order => ReadOrder(order, userName));
    }

    private double ExchangeRate(string currCode) =>
        CountryData?.FirstOrDefault(x => x.CurrencyCode == currCode)?.ExchangeRate ?? 1;

    private void ReadOrder(Order order, string userName)
    {
        var currCode = order.CurrencyInfo?.CurrencyCode ?? "N/A";
        DateTime.TryParse(order.LocalSubmittedDate, out var date);

        if (order.Items is null)
        {
            return;
        }

        foreach (var orderItem in order.Items)
        {
            var price = Regex.Replace(orderItem.TotalListPrice ?? "", "[^0-9.,]", "");

            var amount = BaseHelpers.ParseAmount(currCode, price, CountryData);

            var link = orderItem.ProductOrParentLink;
            var gameDescription = orderItem
                .Description?
                .RemoveSpecialChar()
                .RemoveAccents();

            if (string.IsNullOrEmpty(gameDescription))
            {
                gameDescription = orderItem.LocalTitle?.RemoveSpecialChar().RemoveAccents();
            }

            var productId = orderItem.ProductId;

            var type = orderItem.ItemTypeName;

            var usdPrice = amount / ExchangeRate(currCode);

            var itemsInPack = orderItem.RelatedItems is not null
                ? orderItem
                    .RelatedItems
                    .Items?
                    .OrderBy(x => x.Title)
                    .Select(x => x.Title?.RemoveSpecialChar().RemoveAccents() ?? "")
                : Array.Empty<string>();

            var status = orderItem.ItemState;
            var logoLink = orderItem.LogoLink;

            var duplicateItems = GeneralHistoryInfo.Where(x =>
                x.ProductId == productId &&
                x.Description == gameDescription &&
                x.User == userName).ToList();

            if (duplicateItems.Any())
            {
                var moveToNextItem = false;

                foreach (var duplicateItem in duplicateItems)
                {
                    if (duplicateItem.Date > date)
                    {
                        moveToNextItem = true;
                        continue;
                    }

                    GeneralHistoryInfo.Remove(duplicateItem);
                }

                if (moveToNextItem)
                {
                    continue;
                }
            }

            var hasUniqueProductId = !string.IsNullOrWhiteSpace(productId) &&
                                     !NonUniqueProductIds.Contains(productId, StringComparer.OrdinalIgnoreCase);
            var itemKey = hasUniqueProductId
                ? productId!.Trim()
                : $"{userName}:{productId ?? "NONE"}:{gameDescription ?? "NONE"}";

            GeneralHistoryInfo.Add(new XboxPurchaseHistory
            {
                User = userName,
                ProductId = productId,
                ItemKey = itemKey,
                HasUniqueProductId = hasUniqueProductId,
                Description = gameDescription,
                Type = type,
                Price = amount,
                Currency = currCode,
                UsdPrice = usdPrice,
                Date = date,
                Status = status,
                ItemsInPack = itemsInPack,
                Link = link,
                LinkImage = logoLink
            });
        }
    }

    private async Task<string> GetContentAsStringAsync(ZipArchiveEntry entry)
    {
        await using var entryStream = entry.Open();
        using var reader = new StreamReader(entryStream);
        return await reader.ReadToEndAsync();
    }

    public async Task<List<XboxPurchaseHistory>> ReadHistoryPerUsers(MemoryStream memoryStream)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };

        try
        {
            GeneralHistoryInfo.Clear();

            using (var archive = new ZipArchive(memoryStream, ZipArchiveMode.Read))
            {
                var compactEntry = archive.Entries.FirstOrDefault(x =>
                    string.Equals(x.Name, CompactHistoryFileName, StringComparison.OrdinalIgnoreCase));

                if (compactEntry is not null)
                {
                    var compactJson = await GetContentAsStringAsync(compactEntry);
                    var compactItems = JsonSerializer.Deserialize<List<XboxPurchaseHistory>>(compactJson, options) ?? [];
                    GeneralHistoryInfo = compactItems;
                    return GeneralHistoryInfo;
                }

                var countryData =
                    archive.Entries.FirstOrDefault(x => x.Name.Contains("countryData.json", StringComparison.OrdinalIgnoreCase));

                if (countryData is not null)
                {
                    var jsonContent = await GetContentAsStringAsync(countryData);

                    CountryData = HelperIo.ConvertJsonContent<List<CountryData>>(jsonContent);
                }

                var purchaseFiles = archive
                    .Entries
                    .Where(x => x.FullName.Contains("purchase", StringComparison.OrdinalIgnoreCase) &&
                                x.Name.Contains(".json", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(x => x.FullName);

                foreach (var purchaseFile in purchaseFiles)
                {
                    var fileInfo = new FileInfo(purchaseFile.FullName);

                    List<RootOrderObject> allItems = new();

                    try
                    {
                        var jsonString = await GetContentAsStringAsync(purchaseFile);
                        var rootOrderObject = JsonSerializer.Deserialize<RootOrderObject>(jsonString, options);

                        if (rootOrderObject is not null)
                        {
                            allItems.Add(rootOrderObject);
                        }
                    }
                    catch (Exception e)
                    {
                        Console.Write($"Error in: {purchaseFile.FullName} | {e}");
                        throw;
                    }

                    var historyItems = allItems;

                    historyItems.ForEach(items => ReadHistoryItem(items, fileInfo.Directory?.Name ?? "_DEFAULT"));
                }
            }

            GeneralHistoryInfo = GeneralHistoryInfo
                .OrderByDescending(x => x.Date)
                .ThenBy(x => x.Description)
                .ToList();

            await ApplyHistoricalUsdRatesAsync();

            var duplicateIdsWithoutImportance = new[] { "12345", "NOPRODUCTID" };

            var duplicateProducts = GeneralHistoryInfo
                .GroupBy(x => x.ProductId)
                .Where(x => x.Count() > 1 
                            && string.IsNullOrEmpty(x.Key) is false 
                            && duplicateIdsWithoutImportance.All(y => y != x.Key))
                .Select(x => new
                {
                    ProductId = x.Key
                });

            GeneralHistoryInfo
                .Where(x => duplicateProducts.Any(y => y.ProductId == x.ProductId))
                .ToList()
                .ForEach(x => x.IsDuplicate = true);

            return GeneralHistoryInfo;
        }
        catch (Exception e)
        {
            Console.WriteLine(e);
            throw;
        }
    }

    private async Task ApplyHistoricalUsdRatesAsync()
    {
        var itemsToConvert = GeneralHistoryInfo
            .Where(x => x.Price > 0 &&
                        x.Date != default &&
                        !string.IsNullOrWhiteSpace(x.Currency) &&
                        !string.Equals(x.Currency, "USD", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(x.Currency, "N/A", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (itemsToConvert.Count == 0)
        {
            return;
        }

        await Task.WhenAll(itemsToConvert.Select(async item =>
        {
            var historicalRate = await currencyExchangeService.GetUsdRateAsync(item.Currency!, item.Date);
            if (historicalRate is > 0)
            {
                item.UsdPrice = item.Price / historicalRate.Value;
            }
        }));
    }

    public async Task<byte[]> CreateCompactZipAsync(IEnumerable<XboxPurchaseHistory> items)
    {
        var compactItems = items.Select(x => new XboxPurchaseHistory
        {
            User = x.User,
            ProductId = x.ProductId,
            ItemKey = x.ItemKey,
            HasUniqueProductId = x.HasUniqueProductId,
            Description = x.Description,
            Type = x.Type,
            Price = x.Price,
            Currency = x.Currency,
            UsdPrice = x.UsdPrice,
            Date = x.Date,
            Status = x.Status,
            ItemsInPack = x.ItemsInPack?.ToArray(),
            Link = x.Link,
            LinkImage = x.LinkImage,
            IsDuplicate = x.IsDuplicate
        }).ToList();

        using var memoryStream = new MemoryStream();
        using (var archive = new ZipArchive(memoryStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(CompactHistoryFileName, CompressionLevel.Optimal);
            await using var entryStream = entry.Open();
            await JsonSerializer.SerializeAsync(entryStream, compactItems);
        }

        return memoryStream.ToArray();
    }

    public async Task SaveToFile()
    {
        var results = string.Join("\r\n", GeneralHistoryInfo);

        await using var sw = new StreamWriter("./Xbox Games.csv", false, new UTF8Encoding(true));
        await sw.WriteAsync(results);
        sw.Close();
    }
}