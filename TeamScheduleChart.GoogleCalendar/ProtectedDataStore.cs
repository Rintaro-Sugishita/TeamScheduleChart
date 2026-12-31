using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Google.Apis.Json;
using Google.Apis.Util.Store;

namespace TeamScheduleChart.GoogleCalendar;

/// <summary>サインインの情報を、Windows の利用者ごとの鍵で暗号化して 1 つのファイルに保存する。</summary>
[SupportedOSPlatform("windows")]
public sealed class ProtectedDataStore(string path) : IDataStore
{
    public Task StoreAsync<T>(string key, T value)
    {
        var items = Load();
        items[KeyOf<T>(key)] = NewtonsoftJsonSerializer.Instance.Serialize(value);
        Save(items);
        return Task.CompletedTask;
    }

    public Task DeleteAsync<T>(string key)
    {
        var items = Load();
        if (items.Remove(KeyOf<T>(key))) Save(items);
        return Task.CompletedTask;
    }

    public Task<T> GetAsync<T>(string key) => Task.FromResult(
        Load().TryGetValue(KeyOf<T>(key), out var json) ? NewtonsoftJsonSerializer.Instance.Deserialize<T>(json) : default!);

    public Task ClearAsync()
    {
        File.Delete(path);
        return Task.CompletedTask;
    }

    private static string KeyOf<T>(string key) => $"{typeof(T).Name}|{key}";

    private Dictionary<string, string> Load()
    {
        if (!File.Exists(path)) return [];
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(
                ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser)) ?? [];
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            // 別の PC から写したファイルなどは読めない。サインインし直せば作り直される
            return [];
        }
    }

    private void Save(Dictionary<string, string> items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(items), null, DataProtectionScope.CurrentUser));
    }
}
