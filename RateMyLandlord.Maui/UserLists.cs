using System.Text.Json;

namespace RateMyLandlord.Maui;

/// <summary>A building the user saved or opened: enough to reopen its page later.</summary>
public record BuildingRef(string Address, string Landlord, DateTime At);

/// <summary>
/// The user's own lists, kept on this device in Preferences:
///   • Saved buildings ("♡ Save" on a building page), for comparing places while apartment hunting
///   • Recently viewed buildings, shown on the Search tab
/// Buildings looked up from public records are included even though they aren't in the review store.
/// </summary>
public static class UserLists
{
    private const string SavedKey = "saved_buildings";
    private const string RecentKey = "recent_buildings";
    private const int MaxRecent = 8;

    private static List<BuildingRef>? _saved;
    private static List<BuildingRef>? _recent;

    private const string HiddenKey = "hidden_reviews";
    private const string RulesKey = "accepted_rules_version";

    /// <summary>The version of the review rules this person has agreed to, or 0.</summary>
    public static int AcceptedRules
    {
        get
        {
            try { return Preferences.Default.Get(RulesKey, 0); }
            catch (Exception) { return 0; }
        }
        set
        {
            try { Preferences.Default.Set(RulesKey, value); }
            catch (Exception) { /* ask again next time */ }
        }
    }

    private static HashSet<string>? _hidden;

    /// <summary>Reviews this person chose not to see. Only their screen changes: scores still count them.</summary>
    private static HashSet<string> Hidden
    {
        get
        {
            if (_hidden is not null) return _hidden;
            try { _hidden = [.. Preferences.Default.Get(HiddenKey, "").Split(',', StringSplitOptions.RemoveEmptyEntries)]; }
            catch (Exception) { _hidden = []; }
            return _hidden;
        }
    }

    public static bool IsHidden(string? reviewId) => reviewId is not null && Hidden.Contains(reviewId);

    public static void SetHidden(string reviewId, bool hidden)
    {
        if (hidden) Hidden.Add(reviewId);
        else Hidden.Remove(reviewId);
        try { Preferences.Default.Set(HiddenKey, string.Join(',', Hidden)); }
        catch (Exception) { /* keep working in memory */ }
    }

    /// <summary>Part of deleting the account: forget everything kept about this person on the device.</summary>
    public static void ClearAll()
    {
        _saved = [];
        _recent = [];
        _hidden = [];
        AcceptedRules = 0;
        try
        {
            Preferences.Default.Remove(SavedKey);
            Preferences.Default.Remove(RecentKey);
            Preferences.Default.Remove(HiddenKey);
        }
        catch (Exception) { /* nothing stored */ }
        Changed?.Invoke();
    }

    /// <summary>Raised when either list changes, so open pages can refresh.</summary>
    public static event Action? Changed;

    public static IReadOnlyList<BuildingRef> Saved => _saved ??= Load(SavedKey);
    public static IReadOnlyList<BuildingRef> Recent => _recent ??= Load(RecentKey);

    public static bool IsSaved(string address)
    {
        var key = PropertyStore.AddressKey(address);
        return Saved.Any(s => PropertyStore.AddressKey(s.Address) == key);
    }

    /// <summary>Saves the building, or un-saves it if it was saved. Returns the new state.</summary>
    public static bool ToggleSaved(LandlordProperty property)
    {
        var list = Saved.ToList();
        var key = PropertyStore.AddressKey(property.PropertyAddress);
        var removed = list.RemoveAll(s => PropertyStore.AddressKey(s.Address) == key) > 0;
        if (!removed)
            list.Insert(0, new BuildingRef(property.PropertyAddress, property.LandlordOrManager, DateTime.Now));
        _saved = list;
        Store(SavedKey, list);
        Changed?.Invoke();
        return !removed;
    }

    public static void AddRecent(LandlordProperty property)
    {
        var key = PropertyStore.AddressKey(property.PropertyAddress);
        var list = Recent.Where(r => PropertyStore.AddressKey(r.Address) != key).ToList();
        list.Insert(0, new BuildingRef(property.PropertyAddress, property.LandlordOrManager, DateTime.Now));
        _recent = list.Take(MaxRecent).ToList();
        Store(RecentKey, _recent);
        Changed?.Invoke();
    }

    /// <summary>Forget a building that was taken off this device, so no chip leads back to it.</summary>
    public static void RemoveRecent(string address)
    {
        var key = PropertyStore.AddressKey(address);
        _recent = Recent.Where(r => PropertyStore.AddressKey(r.Address) != key).ToList();
        Store(RecentKey, _recent);
        Changed?.Invoke();
    }

    public static void ClearRecent()
    {
        _recent = [];
        Store(RecentKey, _recent);
        Changed?.Invoke();
    }

    /// <summary>The listing in the app if there is one (with its reviews), otherwise a page-only copy.</summary>
    public static LandlordProperty Open(BuildingRef building) =>
        PropertyStore.FindByAddress(building.Address) ?? new LandlordProperty(building.Landlord, building.Address);

    private static List<BuildingRef> Load(string key)
    {
        try
        {
            var json = Preferences.Default.Get(key, "");
            return json.Length == 0 ? [] : JsonSerializer.Deserialize<List<BuildingRef>>(json) ?? [];
        }
        catch (Exception)
        {
            return []; // unreadable or no preferences store: start empty rather than crash
        }
    }

    private static void Store(string key, List<BuildingRef> list)
    {
        try { Preferences.Default.Set(key, JsonSerializer.Serialize(list)); }
        catch (Exception) { /* keep working in memory */ }
    }
}
