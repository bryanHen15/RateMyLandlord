// Stand-ins for the phone: these names take the place of the MAUI platform services in the app code.
namespace RateMyLandlord.Maui;

/// <summary>One install of the app: its secure storage and preferences.</summary>
public sealed class Phone
{
    public Dictionary<string, string> Secrets { get; } = [];
    public Dictionary<string, object> Settings { get; } = [];
    public static Phone Current { get; set; } = new();

    /// <summary>An unsigned development build on a Mac: storing a secret fails.</summary>
    public bool NoKeychain { get; set; }
}

public static class CloudConfig
{
    public const string SupabaseUrl = "http://127.0.0.1:3999";
    public const string SupabaseAnonKey = "test-anon-key";
    public static bool IsEnabled => true;
}

public sealed class SecureStorage
{
    public static SecureStorage Default { get; } = new();
    public Task<string?> GetAsync(string key) => Task.FromResult(Phone.Current.Secrets.GetValueOrDefault(key));
    public Task SetAsync(string key, string value)
    {
        if (Phone.Current.NoKeychain) throw new InvalidOperationException("A required entitlement is not present.");
        Phone.Current.Secrets[key] = value;
        return Task.CompletedTask;
    }
    public bool Remove(string key) => Phone.Current.Secrets.Remove(key);
}

public sealed class Preferences
{
    public static Preferences Default { get; } = new();
    public T Get<T>(string key, T fallback) => Phone.Current.Settings.TryGetValue(key, out var v) ? (T)v : fallback;
    public void Set<T>(string key, T value) => Phone.Current.Settings[key] = value!;
    public void Remove(string key) => Phone.Current.Settings.Remove(key);
}

public static class MainThread
{
    public static void BeginInvokeOnMainThread(Action action) => action();
}

public static class FileSystem
{
    public static string AppDataDirectory { get; } = Directory.CreateTempSubdirectory("rml-e2e").FullName;
}
