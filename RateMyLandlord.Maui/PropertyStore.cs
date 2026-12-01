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
        var property = new LandlordProperty(landlordOrManager.Trim(), propertyAddress.Trim());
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
        var index = property.Reviews.FindIndex(r => ReferenceEquals(r, original));
        if (index < 0)
            throw new InvalidOperationException("Review not found on this property.");
        property.Reviews[index] = updated;
        Save();
        return updated;
    }

    /// <summary>Finds an existing property with the same address (ignores case, punctuation and extra spaces).</summary>
    public static LandlordProperty? FindByAddress(string propertyAddress)
    {
        var key = Normalize(propertyAddress);
        return Properties.FirstOrDefault(p => Normalize(p.PropertyAddress) == key);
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
                .Where(p => p.LandlordOrManager.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
                .GroupBy(p => Normalize(p.LandlordOrManager))
                .Select(g => (g.First().LandlordOrManager, g.Count()))
                .OrderByDescending(x => x.Item2)
                .ToList();

    public static IEnumerable<LandlordProperty> Search(string? query)
    {
        var q = query?.Trim() ?? "";
        return string.IsNullOrWhiteSpace(q)
            ? Properties
            : Properties.Where(p =>
                p.PropertyAddress.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.LandlordOrManager.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    private static string Normalize(string text) =>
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
                    return loaded;
            }
            catch (JsonException)
            {
                // Keep the unreadable file around instead of silently overwriting the user's data.
                File.Copy(DataPath, DataPath + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
            }
        }

        var seed = new List<LandlordProperty>
        {
            new("Maple Street Management", "124 Maple St")
            {
                Reviews =
                [
                    new TenantReview(2, 2, 3, 3, "Close to transit.", "AC repair took 3 weeks in July.", "Former tenant", DateTime.Today.AddMonths(-3))
                ]
            }
        };
        Save(seed);
        return seed;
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
    string? ProofType = null)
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
    int VerifiedCount = 0);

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

        return new RatingSummary(
            Reviews.Count,
            WeightedAvg(r => r.OverallScore),
            WeightedAvg(r => r.Maintenance),
            WeightedAvg(r => r.Communication),
            WeightedAvg(r => r.Habitability),
            WeightedAvg(r => r.LeaseFairness),
            Reviews.Count(r => r.IsVerified));
    }
}
