namespace XboxTrack.Services;

public interface ILocalStorageService
{
    ValueTask<string?> GetItemAsync(string key);
    ValueTask SetItemAsync(string key, string value);
    ValueTask RemoveItemAsync(string key);
    ValueTask<T?> GetJsonAsync<T>(string key);
    ValueTask SetJsonAsync<T>(string key, T value);
}
