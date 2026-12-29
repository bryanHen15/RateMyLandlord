using System.Text.Json;
using System.Text.Json.Serialization;

namespace RateMyLandlord.Maui;

public static class PropertyStore
{
    private static readonly string DataPath = Path.Combine(FileSystem.AppDataDirectory, "landlords.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static List<LandlordProperty>? _properties;

    public static List<LandlordProperty> Properties => _properties ??= LoadOrSeed();

    public static LandlordProperty AddProperty(string landlordOrManager, string propertyAddress)
    {
        var property = new LandlordProperty(landlordOrManager.Trim(), BuildingAddress(propertyAddress));
        Properties.Add(property);
        Save();
        return property;
    }

    public static void AddReview(LandlordProperty property, TenantReview review)
    {
        property.Reviews.Add(review);
        Save();
    }

    /// <summary>Swap a review for an updated copy (reviews are immutable records).</summary>
    public static TenantReview ReplaceReview(LandlordProperty property, TenantReview original, TenantReview updated)
    {
        var index = property.Reviews.FindIndex(r => SameReview(r, original));
        if (index < 0)
            throw new InvalidOperationException("Review not found on this property.");
        property.Reviews[index] = updated;
        Save();
        return updated;
    }

    public static void DeleteReview(LandlordProperty property, TenantReview review)
    {
        // TODO(backend): only the review's author (or a moderator) may delete it.
        if (property.Reviews.RemoveAll(r => SameReview(r, review)) == 0)
            throw new InvalidOperationException("Review not found on this property.");
        Save();
    }

    /// <summary>Takes a building with no reviews off this device, for one added by mistake.</summary>
    public static bool RemoveEmptyProperty(LandlordProperty property)
    {
        if (property.Reviews.Count > 0 || !Properties.Remove(property))
            return false;
        Save();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Takes the person's own reviews off this device, with any building that only they had reviewed.</summary>
    public static void DeleteMyData()
    {
        RemoveMine(Properties);
        Save();
        // Copies set aside when the file couldn't be read hold the same reviews.
        foreach (var copy in Directory.GetFiles(Path.GetDirectoryName(DataPath)!, Path.GetFileName(DataPath) + ".corrupt-*"))
            File.Delete(copy);
        Changed?.Invoke();
    }

    public static void RemoveMine(List<LandlordProperty> properties)
    {
        foreach (var property in properties)
            property.Reviews.RemoveAll(r => r.IsMine);
        properties.RemoveAll(p => p.Reviews.Count == 0);
    }

    /// <summary>Same review, even if a sync has since swapped in a fresh copy of it.</summary>
    private static bool SameReview(TenantReview a, TenantReview b) =>
        ReferenceEquals(a, b) || (a.Id is not null && a.Id == b.Id);

    /// <summary>Finds an existing property with the same address (ignores case, punctuation and extra spaces).</summary>
    public static LandlordProperty? FindByAddress(string propertyAddress)
    {
        var key = AddressKey(propertyAddress);
        return Properties.FirstOrDefault(p => AddressKey(p.PropertyAddress) == key);
    }

    /// <summary>Other properties run by the same landlord / management company.</summary>
    public static List<LandlordProperty> OtherPropertiesBy(LandlordProperty property)
    {
        var key = Normalize(property.LandlordOrManager);
        return Properties
            .Where(p => p != property && Normalize(p.LandlordOrManager) == key)
            .ToList();
    }

    /// <summary>Properties whose landlord matches any of the names (ignores case and punctuation).</summary>
    public static List<LandlordProperty> PropertiesByLandlord(IEnumerable<string> names)
    {
        var keys = names.Select(Normalize).Where(k => k.Length > 0).ToHashSet();
        return Properties.Where(p => keys.Contains(Normalize(p.LandlordOrManager))).ToList();
    }

    /// <summary>Distinct landlord names (as first entered) whose name contains the query.</summary>
    public static List<(string Name, int Properties)> SearchLandlords(string query) =>
        string.IsNullOrWhiteSpace(query)
            ? []
            : Properties
                .Where(p => !IsPlaceholderLandlord(p.LandlordOrManager) && p.LandlordOrManager.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
                .GroupBy(p => Normalize(p.LandlordOrManager))
                .Select(g => (g.First().LandlordOrManager, g.Count()))
                .OrderByDescending(x => x.Item2)
                .ToList();

    public static IEnumerable<LandlordProperty> Search(string? query)
    {
        var q = query?.Trim() ?? "";
        return string.IsNullOrWhiteSpace(q)
            ? Properties
            : Properties.Where(p => Matches(p, q));
    }

    internal static bool Matches(LandlordProperty property, string query) =>
        AddressMatches(property.PropertyAddress, query) ||
        AddressKey(property.PropertyAddress) == AddressKey(query) || // the same building typed with its state or ZIP
        property.LandlordOrManager.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>A building number followed by a street, e.g. "1520 Sedgwick" or "89-14 Parsons Blvd".</summary>
    public static bool LooksLikeAddress(string? text) =>
        System.Text.RegularExpressions.Regex.IsMatch(text ?? "", @"^\s*\d+(-\d+)?[A-Za-z]?\s+\S{2,}");

    /// <summary>"Ave" finds "Avenue" and the other way round: city records spell the street type out.</summary>
    internal static bool AddressMatches(string address, string query)
    {
        if (address.Contains(query, StringComparison.OrdinalIgnoreCase))
            return true;
        var wanted = SpellOut(query);
        return wanted.Length > 0 && SpellOut(address).Contains(wanted, StringComparison.Ordinal);
    }

    /// <summary>One spelling for street types, "W 42nd" style directions and numbered streets.</summary>
    // A switch, not a static table: touching a static field would run PropertyStore's device-only setup in tests.
    internal static string SpellOut(string text)
    {
        var words = Normalize(text).Split(' ');
        for (var i = 0; i < words.Length; i++)
        {
            var word = words[i];
            // "42nd" is "42". The first word is left alone: it is the house number.
            if (i > 0 && System.Text.RegularExpressions.Regex.IsMatch(word, @"^\d+(st|nd|rd|th)$"))
                word = word[..^2];
            var beforeNumber = i + 1 < words.Length && words[i + 1].Length > 0 && char.IsDigit(words[i + 1][0]);
            words[i] = word switch
            {
                "av" or "ave" => "avenue",
                "blvd" => "boulevard",
                "ct" => "court",
                "dr" => "drive",
                "ln" => "lane",
                "pkwy" => "parkway",
                "pl" => "place",
                "rd" => "road",
                "st" => "street",
                "ter" => "terrace",
                // Only before a number, so "Avenue E" stays as it is.
                "n" when beforeNumber => "north",
                "s" when beforeNumber => "south",
                "e" when beforeNumber => "east",
                "w" when beforeNumber => "west",
                _ => word
            };
        }
        return string.Join(' ', words);
    }

    /// <summary>
    /// Key used to match the same building across spellings, locally and in the shared database. Street types
    /// are spelled out, and a country or "NY" on the end is ignored, as is a ZIP code when the town or borough
    /// is there too (without one, the ZIP is all that tells two "10 Main St" apart). "NJ" and the town stay.
    /// </summary>
    public static string AddressKey(string address)
    {
        // Syncing and searching ask for the same few thousand addresses again and again.
        if (KeyCache.Keys.TryGetValue(address, out var known))
            return known;
        if (KeyCache.Keys.Count >= 20_000)
            KeyCache.Keys.Clear();
        return KeyCache.Keys[address] = ComputeAddressKey(address);
    }

    // Its own class: touching a field of PropertyStore itself would also load the store from disk.
    private static class KeyCache
    {
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Keys = new(StringComparer.Ordinal);
    }

    private static string ComputeAddressKey(string address)
    {
        var building = BuildingAddress(address);
        var key = SpellOut(building);
        key = Trim(key, @" (usa|united states)$");
        if (NamesTown(building))
            key = Trim(key, @"(?<= \S+ \S+) \d{5}( \d{4})?$");
        key = System.Text.RegularExpressions.Regex.Replace(key, " new jersey$", " nj");
        key = System.Text.RegularExpressions.Regex.Replace(key, @" n ([jy])(?= \d{5}|$)", " n$1");
        key = Trim(key, " ny$");
        // "Bronx, New York" and "Yonkers, New York" name the state; "350 5th Ave, New York" means Manhattan.
        key = Trim(key, @"(?<= (bronx|brooklyn|queens|manhattan|staten island)) new york$");
        if (!System.Text.RegularExpressions.Regex.IsMatch(key, @"(?<=\S+ \S+) new york$"))
            return key;
        var parts = building.Split(',', StringSplitOptions.TrimEntries);
        var city = parts.Length == 1 || parts[1].StartsWith("new york", StringComparison.OrdinalIgnoreCase);
        return Trim(key, " new york$") + (city ? " manhattan" : "");

        static string Trim(string text, string pattern) => System.Text.RegularExpressions.Regex.Replace(text, pattern, "");
    }

    /// <summary>A town after a comma (not just the state and ZIP), or a borough written without one.</summary>
    private static bool NamesTown(string address)
    {
        const System.Text.RegularExpressions.RegexOptions any = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
        var parts = address.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return (parts.Length > 1 && !System.Text.RegularExpressions.Regex.IsMatch(parts[1],
                   @"^(n\.?\s?y\.?|n\.?\s?j\.?|new jersey|new york(?=\s*\d)|usa)?\s*(\d{5}(-\d{4})?)?$", any))
            || System.Text.RegularExpressions.Regex.IsMatch(address,
                   @"\b(bronx|brooklyn|queens|manhattan|staten island)\b,?( ny| new york)?,? \d{5}", any);
    }

    /// <summary>Folds listings of the same building into one, keeping every review. Returns true if any were.</summary>
    public static bool MergeDuplicates(List<LandlordProperty> properties)
    {
        var first = new Dictionary<string, LandlordProperty>();
        var merged = false;
        foreach (var property in properties.ToList())
        {
            var key = AddressKey(property.PropertyAddress);
            if (first.TryAdd(key, property))
                continue;
            var kept = first[key];
            kept.Reviews.AddRange(property.Reviews.Where(r => !kept.Reviews.Any(k => k.Id is not null && k.Id == r.Id)));
            if (IsPlaceholderLandlord(kept.LandlordOrManager) && !IsPlaceholderLandlord(property.LandlordOrManager))
                kept.LandlordOrManager = property.LandlordOrManager;
            properties.Remove(property);
            merged = true;
        }
        return merged;
    }

    /// <summary>The building without the apartment: a unit number next to a review would point at the person who wrote it.</summary>
    public static string BuildingAddress(string address) => NycPublicRecords.CleanAddress(address);

    /// <summary>Shown when no landlord is named. Many unrelated buildings share these, so they are never one landlord.</summary>
    public static bool IsPlaceholderLandlord(string name) =>
        string.IsNullOrWhiteSpace(name) || name is "Landlord not registered" or NjPublicRecords.UnknownLandlord or BuildingRegistration.PrivateIndividual;

    /// <summary>Early versions stored an invented review of 124 Maple St. Take it out so it is never shown or uploaded.</summary>
    public static bool RemoveInventedReview(List<LandlordProperty> properties)
    {
        var maple = properties.FirstOrDefault(p => p is { LandlordOrManager: "Maple Street Management", PropertyAddress: "124 Maple St" });
        if (maple is null || maple.Reviews.RemoveAll(r => r is { Pros: "Close to transit.", Cons: "AC repair took 3 weeks in July." }) == 0)
            return false;
        if (maple.Reviews.Count == 0)
            properties.Remove(maple);
        return true;
    }

    /// <summary>Raised after shared reviews are merged in, so open pages can refresh.</summary>
    public static event Action? Changed;

    public static void NotifyChanged()
    {
        Save();
        Changed?.Invoke();
    }

    internal static string Normalize(string text) =>
        string.Join(' ', new string(text.ToLowerInvariant()
                .Select(c => char.IsLetterOrDigit(c) ? c : ' ')
                .ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static List<LandlordProperty> LoadOrSeed()
    {
        if (File.Exists(DataPath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<List<LandlordProperty>>(File.ReadAllText(DataPath));
                if (loaded is { Count: > 0 })
                {
                    // Reviews saved before ids existed get one, so they can be edited and synced.
                    if (RemoveInventedReview(loaded) | EnsureIds(loaded) | MergeDuplicates(loaded))
                        Save(loaded);
                    return loaded;
                }
            }
            catch (JsonException)
            {
                // Keep the unreadable file around instead of silently overwriting the user's data.
                File.Copy(DataPath, DataPath + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
            }
        }

        // Never ship an invented review: everyone starts with an empty list.
        // Debug builds get one listing, clearly marked as made up, so the pages have something to show.
        var seed = new List<LandlordProperty>();
#if DEBUG
        if (!CloudConfig.IsEnabled)
            seed.Add(new("Sample Management (made up)", "124 Maple St (sample)")
            {
                Reviews =
                [
                    new TenantReview(2, 2, 3, 3, "Sample text: close to transit.", "Sample text: AC repair took 3 weeks.", "Former tenant", DateTime.Today.AddMonths(-3),
                        Id: Guid.NewGuid().ToString(), IsMine: false, Synced: true)
                ]
            });
#endif
        Save(seed);
        return seed;
    }

    /// <summary>Gives every review an id. Returns true if any changed.</summary>
    public static bool EnsureIds(List<LandlordProperty> properties)
    {
        var changed = false;
        foreach (var p in properties)
            for (int i = 0; i < p.Reviews.Count; i++)
                if (string.IsNullOrEmpty(p.Reviews[i].Id))
                {
                    p.Reviews[i] = p.Reviews[i] with { Id = Guid.NewGuid().ToString() };
                    changed = true;
                }
        return changed;
    }

    private static void Save(List<LandlordProperty>? data = null) =>
        File.WriteAllText(DataPath, JsonSerializer.Serialize(data ?? Properties, JsonOptions));
}

public record TenantReview(
    int Maintenance,
    int Communication,
    int Habitability,
    int LeaseFairness,
    string Pros,
    string Cons,
    string TenancyStatus = "Unspecified",
    DateTime? SubmittedOn = null,
    VerificationStatus Verification = VerificationStatus.None,
    string? ProofType = null,
    IReadOnlyList<string>? Tags = null,
    bool? WouldRentAgain = null,
    string? Id = null,
    bool IsMine = true,
    bool Synced = false,
    // Set by the shared database: not public yet, taken down by a moderator, and the company's answer.
    bool IsWaiting = false,
    bool IsHidden = false,
    string? Reply = null)
{
    [JsonIgnore]
    public double OverallScore => (Maintenance + Communication + Habitability + LeaseFairness) / 4.0;

    [JsonIgnore]
    public bool IsVerified => Verification == VerificationStatus.Verified;

    /// <summary>Verified reviews count double in averages; everything else counts once.</summary>
    [JsonIgnore]
    public double Weight => IsVerified ? VerificationPolicy.VerifiedWeight : 1.0;
}

public record RatingSummary(
    int ReviewCount,
    double OverallAverage,
    double MaintenanceAvg,
    double CommunicationAvg,
    double HabitabilityAvg,
    double LeaseFairnessAvg,
    int VerifiedCount = 0,
    double? WouldRentAgainShare = null,
    IReadOnlyList<(string Tag, int Count)>? TopTags = null)
{
    /// <summary>No score from fewer reviews than this, so one person can't set a building's rating.</summary>
    public const int MinReviewsForScore = 3;

    /// <summary>False means every average above is 0 and there is no "would rent again" share.</summary>
    public bool HasScore => ReviewCount >= MinReviewsForScore;
}

public class LandlordProperty(string landlordOrManager, string propertyAddress)
{
    public string LandlordOrManager { get; set; } = landlordOrManager;
    public string PropertyAddress { get; set; } = propertyAddress;
    public List<TenantReview> Reviews { get; set; } = [];

    [JsonIgnore]
    public string DisplayTitle => $"{PropertyAddress} — {LandlordOrManager}";

    public RatingSummary GetSummary()
    {
        if (Reviews.Count == 0)
            return new RatingSummary(0, 0, 0, 0, 0, 0);

        var totalWeight = Reviews.Sum(r => r.Weight);
        double WeightedAvg(Func<TenantReview, double> pick) => Reviews.Sum(r => pick(r) * r.Weight) / totalWeight;

        // "Would rent again" is a plain share of the reviewers who answered (older reviews didn't ask).
        var answered = Reviews.Where(r => r.WouldRentAgain is not null).ToList();
        double? rentAgain = answered.Count == 0 ? null : answered.Count(r => r.WouldRentAgain == true) / (double)answered.Count;

        var topTags = Reviews
            .SelectMany(r => (r.Tags ?? []).Distinct())
            .GroupBy(t => t)
            .Select(g => (Tag: g.Key, Count: g.Count()))
            .OrderByDescending(t => t.Count)
            .ThenBy(t => t.Tag, StringComparer.Ordinal)
            .Take(6)
            .ToList();

        var verified = Reviews.Count(r => r.IsVerified);
        if (Reviews.Count < RatingSummary.MinReviewsForScore)
            return new RatingSummary(Reviews.Count, 0, 0, 0, 0, 0, verified, TopTags: topTags);

        return new RatingSummary(
            Reviews.Count,
            WeightedAvg(r => r.OverallScore),
            WeightedAvg(r => r.Maintenance),
            WeightedAvg(r => r.Communication),
            WeightedAvg(r => r.Habitability),
            WeightedAvg(r => r.LeaseFairness),
            verified,
            rentAgain,
            topTags);
    }
}

/// <summary>Quick tags renters can add to a review, so the common stories are easy to scan.</summary>
public static class ReviewTags
{
    public static readonly string[] Positive =
    [
        "Quick repairs", "Responsive landlord", "Deposit returned", "Good heat & hot water",
        "Fair rent increases", "Safe building", "Quiet building", "Clean common areas"
    ];

    public static readonly string[] Negative =
    [
        "Slow repairs", "Pests", "Heat or hot water problems", "Mold or leaks",
        "Deposit withheld", "Hidden fees", "Big rent increases", "Harassment", "Noisy building"
    ];

    public static bool IsNegative(string tag) => Negative.Contains(tag);
}
