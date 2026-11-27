using System.Text.Json;
using Microsoft.JSInterop;

namespace XboxTrack.Services;

public class LocalStorageService(IJSRuntime jsRuntime) : ILocalStorageService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public ValueTask<string?> GetItemAsync(string key) =>
        jsRuntime.InvokeAsync<string?>("localStorage.getItem", key);

    public ValueTask SetItemAsync(string key, string value) =>
        jsRuntime.InvokeVoidAsync("localStorage.setItem", key, value);

    public ValueTask RemoveItemAsync(string key) =>
        jsRuntime.InvokeVoidAsync("localStorage.removeItem", key);

    public async ValueTask<T?> GetJsonAsync<T>(string key)
    {
        var json = await GetItemAsync(key);
        if (string.IsNullOrWhiteSpace(json))
        {
            return default;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch
        {
            return default;
        }
    }

    public ValueTask SetJsonAsync<T>(string key, T value)
    {
        var json = JsonSerializer.Serialize(value, JsonOptions);
        return SetItemAsync(key, json);
    }
}
