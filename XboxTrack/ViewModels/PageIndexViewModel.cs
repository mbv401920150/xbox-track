using MudBlazor;
using XboxTrack.Models;
using XboxTrack.Services;

namespace XboxTrack.ViewModels;

public class PageIndexViewModel(
    IXboxPurchaseService xboxPurchaseService,
    ILocalStorageService localStorage,
    IPersistenceService persistenceService,
    ISnackbar snackbar)
{
    private const string TokenStorageKey = "xboxtrack_token";
    private const string GistIdStorageKey = "xboxtrack_gist_id";
    private const string DataCacheStorageKey = "xboxtrack_data_cache";

    private CancellationTokenSource? _syncDebounceCts;
    private bool _initialized;

    private void NotifyStateChanged() => OnChange?.Invoke();
    public event Action? OnChange;

    public bool IsLoading { get; set; }
    public bool IsSyncing { get; private set; }
    public bool HasPendingChanges { get; private set; }
    public DateTimeOffset? LastSyncedAt { get; private set; }

    public string Token { get; set; } = string.Empty;
    public string? GistId { get; private set; }
    public bool IsConnected => !string.IsNullOrWhiteSpace(Token) && !string.IsNullOrWhiteSpace(GistId);

    public XboxTrackUserData UserData { get; private set; } = new();
    public IReadOnlyList<string> Categories => UserData.Categories;
    public List<XboxPurchaseHistory> PurchaseHistory { get; set; } = [];

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        Token = await localStorage.GetItemAsync(TokenStorageKey) ?? string.Empty;
        GistId = await localStorage.GetItemAsync(GistIdStorageKey);

        var cached = await localStorage.GetJsonAsync<XboxTrackUserData>(DataCacheStorageKey);
        if (cached is not null)
        {
            NormalizeUserData(cached);
            UserData = cached;
        }

        NotifyStateChanged();
    }

    public async Task GetPurchaseItems(MemoryStream memoryStream)
    {
        try
        {
            IsLoading = true;
            NotifyStateChanged();

            PurchaseHistory = await xboxPurchaseService.ReadHistoryPerUsers(memoryStream);

            if (!string.IsNullOrWhiteSpace(Token))
            {
                await ConnectAndLoadGistInternalAsync(showSuccessSnackbar: true);
            }

            ApplyMetadataToHistory();
        }
        finally
        {
            IsLoading = false;
            NotifyStateChanged();
        }
    }

    public Task<byte[]> CreateCompactZipAsync() =>
        xboxPurchaseService.CreateCompactZipAsync(PurchaseHistory);

    public async Task<bool> ConnectTokenAsync(string newToken)
    {
        Token = newToken.Trim();
        if (string.IsNullOrWhiteSpace(Token))
        {
            await DisconnectTokenAsync();
            return true;
        }

        GistId = null;
        var connected = await ConnectAndLoadGistInternalAsync(showSuccessSnackbar: true);
        if (connected)
        {
            ApplyMetadataToHistory();
            NotifyStateChanged();
        }

        return connected;
    }

    public async Task DisconnectTokenAsync()
    {
        Token = string.Empty;
        GistId = null;
        LastSyncedAt = null;
        HasPendingChanges = false;

        await localStorage.RemoveItemAsync(TokenStorageKey);
        await localStorage.RemoveItemAsync(GistIdStorageKey);

        snackbar.Add("Token disconnected. Data remains in local cache.", Severity.Info);
        NotifyStateChanged();
    }

    public async Task UpdateItemMetadataAsync(XboxPurchaseHistory item)
    {
        if (string.IsNullOrWhiteSpace(item.ItemKey))
        {
            return;
        }

        var normalizedCategories = item.Categories
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        item.Categories = normalizedCategories;

        var isEmpty = !item.Completed &&
                      normalizedCategories.Count == 0 &&
                      string.IsNullOrWhiteSpace(item.Notes);

        if (isEmpty)
        {
            UserData.Items.Remove(item.ItemKey);
        }
        else
        {
            UserData.Items[item.ItemKey] = new ItemMetadata
            {
                IsCompleted = item.Completed,
                Categories = [.. normalizedCategories],
                Comment = string.IsNullOrWhiteSpace(item.Notes) ? null : item.Notes,
                UpdatedAt = DateTimeOffset.UtcNow
            };
        }

        // Keep duplicate rows with the same ItemKey in sync
        foreach (var matching in PurchaseHistory.Where(x =>
                     !ReferenceEquals(x, item) &&
                     string.Equals(x.ItemKey, item.ItemKey, StringComparison.OrdinalIgnoreCase)))
        {
            matching.Completed = item.Completed;
            matching.Categories = [.. normalizedCategories];
            matching.Notes = item.Notes;
        }

        await PersistLocalAndScheduleSyncAsync();
    }

    public async Task AddCategoryAsync(string category)
    {
        var trimmed = category.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) ||
            UserData.Categories.Any(c => string.Equals(c, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        UserData.Categories.Add(trimmed);
        await PersistLocalAndScheduleSyncAsync();
    }

    public async Task RenameCategoryAsync(string oldName, string newName)
    {
        var trimmedNew = newName.Trim();
        if (string.IsNullOrWhiteSpace(trimmedNew) ||
            string.Equals(oldName, trimmedNew, StringComparison.OrdinalIgnoreCase) ||
            UserData.Categories.Any(c => string.Equals(c, trimmedNew, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var index = UserData.Categories.FindIndex(c => string.Equals(c, oldName, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return;
        }

        UserData.Categories[index] = trimmedNew;

        foreach (var meta in UserData.Items.Values)
        {
            var metaIndex = meta.Categories.FindIndex(c => string.Equals(c, oldName, StringComparison.OrdinalIgnoreCase));
            if (metaIndex >= 0)
            {
                meta.Categories[metaIndex] = trimmedNew;
                meta.Categories = meta.Categories.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                meta.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }

        foreach (var item in PurchaseHistory)
        {
            var itemIndex = item.Categories.FindIndex(c => string.Equals(c, oldName, StringComparison.OrdinalIgnoreCase));
            if (itemIndex >= 0)
            {
                item.Categories[itemIndex] = trimmedNew;
                item.Categories = item.Categories.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        await PersistLocalAndScheduleSyncAsync();
    }

    public async Task DeleteCategoryAsync(string category)
    {
        UserData.Categories.RemoveAll(c => string.Equals(c, category, StringComparison.OrdinalIgnoreCase));

        foreach (var meta in UserData.Items.Values)
        {
            if (meta.Categories.RemoveAll(c => string.Equals(c, category, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                meta.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }

        foreach (var item in PurchaseHistory)
        {
            item.Categories.RemoveAll(c => string.Equals(c, category, StringComparison.OrdinalIgnoreCase));
        }

        await PersistLocalAndScheduleSyncAsync();
    }

    public async Task SyncToGistAsync(bool showSuccessFeedback = false)
    {
        if (!IsConnected || IsSyncing)
        {
            return;
        }

        try
        {
            IsSyncing = true;
            NotifyStateChanged();

            await persistenceService.SaveAsync(Token, GistId!, UserData);
            HasPendingChanges = false;
            LastSyncedAt = DateTimeOffset.Now;

            if (showSuccessFeedback)
            {
                snackbar.Add("Changes saved to GitHub Gist.", Severity.Success);
            }
        }
        catch (Exception ex)
        {
            HasPendingChanges = true;
            snackbar.Add($"Failed to sync with Gist: {ex.Message}", Severity.Error);
        }
        finally
        {
            IsSyncing = false;
            NotifyStateChanged();
        }
    }

    private async Task<bool> ConnectAndLoadGistInternalAsync(bool showSuccessSnackbar)
    {
        try
        {
            IsSyncing = true;
            NotifyStateChanged();

            var (gistId, data) = await persistenceService.ConnectAndLoadAsync(Token, GistId);
            NormalizeUserData(data);
            GistId = gistId;
            UserData = data;
            HasPendingChanges = false;
            LastSyncedAt = DateTimeOffset.Now;

            await localStorage.SetItemAsync(TokenStorageKey, Token.Trim());
            await localStorage.SetItemAsync(GistIdStorageKey, gistId);
            await localStorage.SetJsonAsync(DataCacheStorageKey, UserData);

            if (showSuccessSnackbar)
            {
                snackbar.Add($"Connected to GitHub Gist ({UserData.Items.Count} saved items).", Severity.Success);
            }

            return true;
        }
        catch (Exception ex)
        {
            snackbar.Add($"Could not connect to Gist: {ex.Message}", Severity.Warning);
            return false;
        }
        finally
        {
            IsSyncing = false;
            NotifyStateChanged();
        }
    }

    private static void NormalizeUserData(XboxTrackUserData data)
    {
        var normalizedItems = new Dictionary<string, ItemMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in data.Items)
        {
            normalizedItems[kvp.Key] = kvp.Value;
        }
        data.Items = normalizedItems;

        foreach (var meta in data.Items.Values)
        {
            if (!string.IsNullOrWhiteSpace(meta.Category) &&
                !meta.Categories.Any(c => string.Equals(c, meta.Category, StringComparison.OrdinalIgnoreCase)))
            {
                meta.Categories.Add(meta.Category);
            }

            meta.Category = null;
            meta.Categories = meta.Categories
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    private void ApplyMetadataToHistory()
    {
        foreach (var item in PurchaseHistory)
        {
            if (string.IsNullOrWhiteSpace(item.ItemKey))
            {
                continue;
            }

            if (UserData.Items.TryGetValue(item.ItemKey, out var meta))
            {
                item.Completed = meta.IsCompleted;
                item.Categories = [.. meta.Categories];
                item.Notes = meta.Comment;
            }
            else
            {
                item.Completed = false;
                item.Categories = [];
                item.Notes = null;
            }
        }
    }

    private async Task PersistLocalAndScheduleSyncAsync()
    {
        HasPendingChanges = IsConnected;
        await localStorage.SetJsonAsync(DataCacheStorageKey, UserData);
        NotifyStateChanged();

        if (!IsConnected)
        {
            return;
        }

        _syncDebounceCts?.Cancel();
        _syncDebounceCts?.Dispose();
        _syncDebounceCts = new CancellationTokenSource();
        var ct = _syncDebounceCts.Token;

        try
        {
            await Task.Delay(1200, ct);
            await SyncToGistAsync();
        }
        catch (TaskCanceledException)
        {
            // Debounced by a newer edit
        }
    }
}
