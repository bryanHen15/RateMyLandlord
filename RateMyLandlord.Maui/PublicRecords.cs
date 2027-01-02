using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RateMyLandlord.Maui;

public record BuildingMatch(string Label, string Address, string Borough, string Bbl, string Bin);

public record ViolationItem(string Class, DateTime? InspectionDate, string Description);

/// <param name="LastThreeYears">Class A to C violations issued in the last 3 years.</param>
/// <param name="OpenOrders">Open class I entries: city orders and notices, such as for an unregistered owner.</param>
public record ViolationSummary(int OpenA, int OpenB, int OpenC, int LastThreeYears, IReadOnlyList<ViolationItem> RecentOpen,
    int OpenOrders = 0)
{
    public int OpenTotal => OpenA + OpenB + OpenC;
}

/// <param name="Orders">Open class I entries: city orders and notices, including orders to vacate.</param>
public record OpenViolationCounts(int A, int B, int C, int Orders = 0)
{
    public int Total => A + B + C;
}

public record ComplaintCount(string Type, int Count);

/// <param name="RanOut">When the registration ended, if it has: the names may be out of date.</param>
public record BuildingRegistration(string? Owner, string? ManagingAgent, bool HasIndividual = false, DateTime? RanOut = null)
{
    /// <summary>Best name to show as "the landlord": the management company if registered, else the owner.</summary>
    public string? DisplayLandlord => ManagingAgent ?? Owner ?? (HasIndividual ? PrivateIndividual : null);

    /// <summary>Shown instead of a private person's name.</summary>
    public const string PrivateIndividual = "Private individual";
}

/// <summary>
/// How wide the HPD violation lookup is. Most NYC tax lots hold one building, but complexes
/// (e.g. Co-op City, ~220 buildings on one lot) put many buildings on the same BBL.
/// </summary>
public enum RecordScope
{
    /// <summary>Everything on the tax lot (BBL). Default.</summary>
    Lot,
    /// <summary>Only this building (BIN).</summary>
    Building
}

public record PublicRecordReport(
    BuildingMatch Building,
    RecordScope Scope,
    int BuildingsOnLot,
    ViolationSummary Violations,
    IReadOnlyList<ComplaintCount> Complaints311,
    int Total311,
    BuildingRegistration? Registration,
    TenantRedFlags? RedFlags = null,
    bool ComplaintsLoaded = true,
    bool ViolationsLoaded = true,
    bool DetailsLoaded = true)
{
    /// <summary>A source didn't answer, so the page says so and asks again next time.</summary>
    public bool Incomplete => !ComplaintsLoaded || !ViolationsLoaded || !DetailsLoaded || RedFlags is { Incomplete: true };

    /// <summary>
    /// The court, vacate, bedbug and rat records are kept by tax lot, so on a lot with several buildings (or when
    /// the number of buildings didn't load) they may be about a different one.
    /// </summary>
    public bool RedFlagsMayBeAnotherBuilding => BuildingsOnLot > 1 || !DetailsLoaded || RedFlags?.Buildings?.BuildingsNamed > 1;

    /// <summary>
    /// The most serious things on record, in a few words each, for the top of the page. Empty doesn't mean the
    /// building is fine: it means none of these showed up in what loaded.
    /// </summary>
    public IReadOnlyList<string> Problems(DateTime? today = null)
    {
        var found = new List<string>();
        var lot = RedFlagsMayBeAnotherBuilding ? " (on this tax lot)" : "";
        if (RedFlags?.Vacates is { NotLifted: > 0 } order)
            found.Add("An HPD vacate order with no lift date" + (order.Dated is { } dated ? $", from {dated.Year}" : "") + lot);
        var violationLot = Scope == RecordScope.Lot ? lot : "";
        if (Violations.OpenC > 0)
            found.Add(Count(Violations.OpenC, "immediately hazardous violation") + " open" + violationLot);
        if (Violations.OpenB > 0)
            found.Add(Count(Violations.OpenB, "hazardous violation") + " open" + violationLot);
        if (RedFlags is not { } f)
            return found;
        if (f.Buildings is { MostSerious: > 0 } dob)
            found.Add(Count(dob.MostSerious, "Class 1 (immediately hazardous) Buildings Department summons", "es") +
                      " not marked resolved" + lot);
        if (f.HarassmentFinding)
            found.Add("A tenant harassment finding" +
                      (f.HarassmentCaseOpened is { } opened ? $", case opened {opened.Year}" : "") + lot);
        if (f.OpenLitigations > 0)
            found.Add(Count(f.OpenLitigations, "open housing court case") + lot);
        if (f.Evictions3Years >= 3)
            found.Add($"{f.Evictions3Years} evictions in 3 years" + lot);
        // A bedbug filing covers one year, so only a recent one says something about now.
        if (f.HasBedbugs && f.BedbugFiledOn is { } filed && filed >= (today ?? DateTime.Today).AddYears(-2))
            found.Add($"Bedbugs reported in the owner's {filed.Year} filing" + lot);
        if (f.Rodents is { RatFindings: > 0 })
            found.Add("Rats found by city inspectors in the last 3 years" + lot);
        return found;
    }

    private static string Count(int n, string what, string plural = "s") => $"{n:N0} {what}{(n == 1 ? "" : plural)}";
}

/// <summary>Court and health records renters ask about most: evictions, HPD lawsuits, harassment findings, bedbugs.</summary>
public record TenantRedFlags(
    int Evictions3Years,
    DateTime? LastEviction,
    int OpenLitigations,
    int Litigations3Years,
    bool HarassmentFinding,
    int BedbugInfestedUnits,
    int? BedbugTotalUnits,
    DateTime? BedbugFiledOn,
    RodentSummary? Rodents = null,
    VacateSummary? Vacates = null,
    bool EvictionsLoaded = true,
    bool LitigationLoaded = true,
    bool BedbugsLoaded = true,
    DateTime? HarassmentCaseOpened = null,
    BuildingsSummary? Buildings = null)
{
    public bool HasEvictions => Evictions3Years > 0;
    public bool HasBedbugs => BedbugInfestedUnits > 0;

    /// <summary>A source didn't answer, so its part is unknown rather than empty.</summary>
    public bool Incomplete => !EvictionsLoaded || !LitigationLoaded || !BedbugsLoaded || Rodents is null || Vacates is null || Buildings is null;

    public bool AnyLoaded => EvictionsLoaded || LitigationLoaded || BedbugsLoaded || Rodents is not null || Vacates is not null || Buildings is not null;
}

/// <summary>
/// Department of Buildings summonses (construction, elevator, boiler and other safety rules) issued in the last
/// 3 years that the city still marks active. "Active" means not resolved; it isn't a ruling, and many are still
/// waiting for a hearing, so the app never calls them proven violations.
/// </summary>
/// <param name="MostSerious">Those in Class 1, which the city calls immediately hazardous.</param>
public record BuildingsSummary(int Active, int MostSerious, DateTime? Latest, int BuildingsNamed = 0);

/// <summary>Health Department rat inspections of the lot in the last 3 years.</summary>
public record RodentSummary(int Inspections, int RatFindings, DateTime? LastRatFinding);

/// <summary>
/// HPD orders to vacate all or part of a building. About half of all orders in the city's data have no lift date,
/// some from many years ago, so the app says what the record shows rather than that people are still barred.
/// The Buildings Department issues vacate orders too; those aren't in this data.
/// </summary>
/// <param name="NotLifted">Orders with no lift date on record.</param>
/// <param name="EntireBuilding">One of those covers a whole building.</param>
/// <param name="Reason">The city's reason for the latest one (a whole-building one if there is any), e.g. "Fire Damage".</param>
/// <param name="Dated">That order's date; null when the city's date is missing or clearly wrong.</param>
/// <param name="Lifted3Years">Orders lifted in the last 3 years.</param>
public record VacateSummary(int NotLifted, bool EntireBuilding, string? Reason, DateTime? Dated, int Lifted3Years);

public record VacateRow(string? Type, string? Reason, DateTime? Effective, DateTime? Rescinded);

/// <summary>One row of HPD's Housing Litigations dataset, reduced to what the summary needs.</summary>
public record LitigationRow(string? Status, string? HarassmentFinding, DateTime? Opened);

/// <summary>
/// Looks up free NYC public housing data for an address, so buildings without tenant reviews
/// still have something useful to show:
///   1. NYC GeoSearch (Planning Labs)     address → BBL (tax lot) + BIN (building id)
///   2. HPD Housing Maintenance Violations (NYC Open Data, wvxf-dwi5)
///   3. 311 Service Requests, HPD agency only (erm2-nwe9)
///   4. HPD Multiple Dwelling Registrations + Contacts (tesw-yqqr, feu5-w2e2) → owner / managing agent
///   5. Red flags: marshal evictions (6z8x-wfk4), HPD housing litigations (59kj-x8nc), bedbug filings (wz6d-d3jb),
///      vacate orders (tb8q-a3ar), Health Department rat inspections (p937-wjvj),
///      Department of Buildings summonses (6bgk-3dad; only counts, never the named respondent)
/// No API keys needed. Unauthenticated Socrata requests are rate-limited; add an app token
/// (X-App-Token header) once real traffic arrives.
/// </summary>
public static class NycPublicRecords
{
    private const string GeoSearchUrl = "https://geosearch.planninglabs.nyc/v2/search";
    private const string OpenDataUrl = "https://data.cityofnewyork.us/resource";

    private static readonly HttpClient Http = CreateClient();
    private static readonly Dictionary<string, Task<PublicRecordReport?>> Cache = new();
    private static readonly Dictionary<string, Task<BuildingMatch?>> GeocodeCache = new();
    private static readonly Dictionary<string, Task<OpenViolationCounts?>> SnapshotCache = new();
    private static readonly Dictionary<string, Task<int>> LotCountCache = new();
    private static readonly Dictionary<string, Task<(IReadOnlyList<ComplaintCount> Top, int Total)>> ComplaintsCache = new();
    private static readonly Dictionary<string, Task<BuildingRegistration?>> RegistrationCache = new();
    private static readonly Dictionary<string, Task<TenantRedFlags?>> RedFlagsCache = new();

    // Search results can show many cards at once; don't fire dozens of requests in parallel.
    private static readonly SemaphoreSlim SnapshotThrottle = new(3);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BuildingRater/1.0");
        return client;
    }

    /// <summary>Full report for an address. Returns null if it isn't a recognizable NYC building. Results are cached per session.</summary>
    public static Task<PublicRecordReport?> GetReportAsync(string address, RecordScope scope = RecordScope.Lot) =>
        CachedAsync(Cache, $"{scope}|{address}", () => LoadReportAsync(address, scope),
            report => report is not { Incomplete: true });

    /// <summary>
    /// Cheap per-building check used on search cards: geocode + one grouped count of open HPD
    /// violations (no 311 or registration). Null if the address isn't an NYC building. Cached per session.
    /// </summary>
    public static Task<OpenViolationCounts?> GetOpenViolationsAsync(string address) =>
        CachedAsync(SnapshotCache, address, async () =>
        {
            await SnapshotThrottle.WaitAsync();
            try
            {
                var building = await GeocodeCachedAsync(address);
                if (building is null)
                    return null;
                var rows = await SoqlAsync("wvxf-dwi5",
                    ("$select", "class, count(*) AS n"),
                    ("$where", $"bbl='{building.Bbl}' AND violationstatus='Open'"),
                    ("$group", "class"));
                int Of(string cls) => rows.Where(r => Str(r, "class") == cls).Sum(r => Int(r, "n"));
                return new OpenViolationCounts(Of("A"), Of("B"), Of("C"), Of("I"));
            }
            finally
            {
                SnapshotThrottle.Release();
            }
        });

    private static Task<BuildingMatch?> GeocodeCachedAsync(string address) =>
        CachedAsync(GeocodeCache, address, () => GeocodeAsync(address));

    /// <summary>
    /// One in-flight/finished task per address; failed lookups are retried next time, and so are finished ones
    /// that <paramref name="keep"/> turns down.
    /// </summary>
    internal static Task<T> CachedAsync<T>(Dictionary<string, Task<T>> cache, string address, Func<Task<T>> load,
        Func<T, bool>? keep = null)
    {
        var key = address.Trim().ToLowerInvariant();
        lock (cache)
        {
            if (cache.TryGetValue(key, out var cached) && !cached.IsFaulted && !cached.IsCanceled &&
                (keep is null || !cached.IsCompleted || keep(cached.Result)))
                return cached;
            var task = load();
            cache[key] = task;
            return task;
        }
    }

    private static async Task<PublicRecordReport?> LoadReportAsync(string address, RecordScope scope)
    {
        var building = await GeocodeCachedAsync(address);
        if (building is null)
            return null;
        var detailsLoaded = true;

        // HPD violations can be filtered per building (BIN) or per tax lot (BBL).
        // 311 only records the BBL, so complaints are always lot-wide.
        // Without its own building number there is nothing to filter "this building" by: the whole lot it is.
        var hasBin = HasOwnBin(building.Bin);
        if (!hasBin)
            scope = RecordScope.Lot;
        var violationFilter = scope == RecordScope.Building ? $"bin='{building.Bin}'" : $"bbl='{building.Bbl}'";

        // Only the violation queries depend on scope; the rest is cached per lot/building so
        // switching scope doesn't re-run the slow 311 query.
        var violations = OrDefault(GetViolationsAsync(violationFilter));
        // Extras: if one fails, show the report without it and ask again next time.
        var buildingsOnLot = OrElse(CachedAsync(LotCountCache, building.Bbl, () => CountBuildingsOnLotAsync(building.Bbl)).WaitAsync(ExtraWait), 1,
            () => detailsLoaded = false);
        var complaints = ComplaintsOrNoneAsync(building.Bbl);
        var ownerFilter = RegistrationFilter(building.Bin, building.Bbl);
        var registration = OrElse(CachedAsync(RegistrationCache, ownerFilter, () => GetRegistrationAsync(ownerFilter, byLot: !hasBin))
                .WaitAsync(ExtraWait), null,
            () => detailsLoaded = false);
        // A report with a source missing is shown, but asked for again next time.
        var redFlags = CachedAsync(RedFlagsCache, building.Bbl, () => GetRedFlagsAsync(building.Bbl), f => f is not { Incomplete: true });
        await Task.WhenAll(violations, buildingsOnLot, complaints, registration, redFlags);

        // With nothing at all to show, say so instead: most likely the device is offline.
        if (violations.Result is null && !complaints.Result.Loaded && redFlags.Result is not { AnyLoaded: true })
            throw new HttpRequestException("NYC Open Data didn't answer.");

        return new PublicRecordReport(building, scope, buildingsOnLot.Result,
            violations.Result ?? new ViolationSummary(0, 0, 0, 0, []),
            complaints.Result.Top, complaints.Result.Total, registration.Result, redFlags.Result,
            complaints.Result.Loaded, violations.Result is not null, detailsLoaded);
    }

    /// <summary>Violations matter most, so they get a little longer than the extras.</summary>
    private static readonly TimeSpan ViolationWait = TimeSpan.FromSeconds(15);

    private static async Task<T?> OrDefault<T>(Task<T> task) where T : class
    {
        try { return await task.WaitAsync(ViolationWait); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or TimeoutException) { return null; }
    }

    /// <summary>311 is a very large dataset and the likeliest to time out; the violations are still worth showing without it.</summary>
    private static async Task<(IReadOnlyList<ComplaintCount> Top, int Total, bool Loaded)> ComplaintsOrNoneAsync(string bbl)
    {
        try
        {
            var (top, total) = await CachedAsync(ComplaintsCache, bbl, () => Get311Async(bbl)).WaitAsync(ViolationWait);
            return (top, total, true);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or TimeoutException)
        {
            return ([], 0, false);
        }
    }

    /// <summary>The value, or the fallback when the request fails or times out.</summary>
    internal static async Task<T> OrElse<T>(Task<T> task, T fallback, Action? failed = null)
    {
        try
        {
            return await task;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or TimeoutException)
        {
            failed?.Invoke();
            return fallback;
        }
    }

    /// <summary>Distinct buildings on the lot that appear in HPD's records (1 for most addresses).</summary>
    private static async Task<int> CountBuildingsOnLotAsync(string bbl)
    {
        var rows = await SoqlAsync("wvxf-dwi5",
            ("$select", "count(distinct bin) AS b"),
            ("$where", $"bbl='{bbl}'"));
        return Math.Max(1, rows.Sum(r => Int(r, "b")));
    }

    /// <summary>
    /// The city's geocoder gives "1000000" to "5000000" (the borough and zeros) when it has no number for a
    /// building. Unrelated buildings share those, so nothing may be looked up by them.
    /// </summary>
    public static bool HasOwnBin(string bin) => !bin.EndsWith("000000", StringComparison.Ordinal);

    /// <summary>Which HPD registration is this building's: by its own number, else by its tax lot.</summary>
    public static string RegistrationFilter(string bin, string bbl) => HasOwnBin(bin)
        ? $"bin='{bin}'"
        : string.Create(CultureInfo.InvariantCulture,
            $"boroid='{bbl[..1]}' AND block='{int.Parse(bbl.AsSpan(1, 5), CultureInfo.InvariantCulture)}' AND lot='{int.Parse(bbl.AsSpan(6), CultureInfo.InvariantCulture)}'");

    /// <summary>
    /// The landlord to list a newly found building under. A registration that ran out over a year ago names
    /// nobody now, and "not registered" is only said when the city was asked about this very building and had nothing.
    /// </summary>
    public static string LandlordFor(PublicRecordReport report, DateTime today)
    {
        if (report.Registration is { } reg)
            return !(reg.RanOut < today.AddYears(-1)) && reg.DisplayLandlord is { } name ? name : NjPublicRecords.UnknownLandlord;
        return report.DetailsLoaded && HasOwnBin(report.Building.Bin) ? "Landlord not registered" : NjPublicRecords.UnknownLandlord;
    }

    // ---------- 1. Geocoding ----------

    public static async Task<BuildingMatch?> GeocodeAsync(string address)
    {
        var cleaned = CleanAddress(address);
        var houseNumber = LeadingHouseNumber(cleaned);
        if (houseNumber is null)
            return null; // need a street number to identify a single building

        using var doc = await GetJsonAsync($"{GeoSearchUrl}?size=10&text={Uri.EscapeDataString(cleaned)}");
        return PickBuilding(cleaned, doc.RootElement);
    }

    /// <summary>
    /// GeoSearch answers with the nearest thing it has, even for a street or town that isn't in New York City. Only a
    /// result with the same house number, street and (if typed) borough or neighborhood is the building meant, so a
    /// violation record is never shown on somebody else's building. When two different places fit, neither is picked.
    /// </summary>
    internal static BuildingMatch? PickBuilding(string typed, JsonElement answer)
    {
        var houseNumber = LeadingHouseNumber(typed);
        if (houseNumber is null || !answer.TryGetProperty("features", out var features))
            return null;

        var found = new List<(BuildingMatch Match, string Street, bool Exact)>();
        foreach (var feature in features.EnumerateArray())
        {
            var props = feature.GetProperty("properties");
            if (!props.TryGetProperty("addendum", out var addendum) || !addendum.TryGetProperty("pad", out var pad))
                continue;

            string Text(JsonElement from, string name) =>
                from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
            var bbl = Text(pad, "bbl");
            var bin = Text(pad, "bin");
            var borough = Text(props, "borough");
            var street = Text(props, "street");
            if (!IsDigits(bbl, 10) || !IsDigits(bin, 7) || NormalizeNumber(Text(props, "housenumber")) != NormalizeNumber(houseNumber))
                continue;
            if (CompareAddress(typed[(typed.IndexOf(houseNumber, StringComparison.Ordinal) + houseNumber.Length)..],
                    street, borough, Text(props, "neighbourhood"), Text(props, "postalcode")) is not { } exact)
                continue;

            var name = Text(props, "name") is { Length: > 0 } n ? n : typed;
            var label = Text(props, "label") is { Length: > 0 } l ? l : name;
            var pretty = $"{ToTitle(name)}, {borough}".TrimEnd(',', ' ');
            found.Add((new BuildingMatch(label.Replace(", USA", ""), pretty, borough, bbl, bin), street, exact));
        }

        if (found.Any(f => f.Exact))
            found.RemoveAll(f => !f.Exact);
        // The city lists one street under several spellings ("ST MARKS PLACE", "SAINT MARK'S PLACE").
        return found.Select(f => (f.Match.Borough, string.Join(' ', StreetWords(f.Street)))).Distinct().Count() == 1 ? found[0].Match : null;
    }

    private static readonly string[] Boroughs = ["staten island", "manhattan", "brooklyn", "queens", "bronx"];

    /// <summary>
    /// Whether what was typed after the house number names this street and place. Null if it doesn't; otherwise
    /// true when the street was typed in full.
    /// </summary>
    private static bool? CompareAddress(string afterNumber, string street, string borough, string neighbourhood, string zip)
    {
        var parts = afterNumber.TrimStart(' ', ',').Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return null;
        var typed = StreetWords(parts[0]);
        var place = PropertyStore.Normalize(string.Join(' ', parts.Skip(1)));

        // Without commas the town is on the end of the street: take it off.
        var names = Boroughs.Append(PropertyStore.Normalize(neighbourhood)).Where(x => x.Length > 0).ToList();
        for (var peeled = true; peeled && typed.Count > 1;)
        {
            peeled = false;
            var joined = string.Join(' ', typed);
            foreach (var end in names.Concat(["usa", "ny", "new york"]).Append(typed[^1].Length == 5 && typed[^1].All(char.IsDigit) ? typed[^1] : "usa"))
            {
                if (!joined.EndsWith(" " + end, StringComparison.Ordinal))
                    continue;
                typed.RemoveRange(typed.Count - end.Split(' ').Length, end.Split(' ').Length);
                place = $"{end} {place}".Trim();
                peeled = true;
                break;
            }
        }

        var actual = StreetWords(street);
        bool StartsWith(List<string> longer, List<string> shorter) =>
            shorter.Count > 0 && shorter.Count <= longer.Count && shorter.Select((w, i) => SameWord(w, longer[i])).All(x => x);
        var exact = typed.Count == actual.Count && StartsWith(typed, actual);
        // "Sedgwick" for "Sedgwick Avenue": only the street type may be left off. "Central Park" is not
        // "Central Park West", and "Broadway" is a whole name, not the start of "Broadway Terrace".
        var typeLeftOff = actual.Count == typed.Count + 1 && StreetTypeWords.Contains(actual[^1]) && StartsWith(actual, typed)
                          && typed is not ["broadway"] and not ["bowery"];
        // "42nd Street" for "West 42 Street", only where there is no plain "42 Street" to mix it up with.
        var direction = actual.Count > 1 && actual[0] is "north" or "south" or "east" or "west" && actual[1].All(char.IsDigit)
                        && borough is "Manhattan" or "Bronx";
        // The same for "Fordham Road" and "East Fordham Road" in the Bronx.
        direction |= borough == "Bronx" && actual.Count > 2 && actual[0] is "east" or "west" && StreetTypeWords.Contains(actual[^1])
                     && actual[1] is not ("broadway" or "end");
        if (!exact && !typeLeftOff && !(direction && typed.SequenceEqual(actual.Skip(1))))
            return null;
        return InPlace(place, borough, neighbourhood, zip) ? exact : null;
    }

    private static readonly string[] StreetTypeWords =
        ["avenue", "street", "road", "boulevard", "place", "drive", "lane", "court", "terrace", "parkway"];

    private static List<string> StreetWords(string street) =>
        // The leading 0 stands in for the house number, so "42nd" at the start of the street is read as "42".
        PropertyStore.SpellOut("0 " + street.Replace("'", "").Replace("’", "")).Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(w => w switch
        {
            "saint" => "street", // "St" was spelled out as "street" on both sides
            "first" => "1", "second" => "2", "third" => "3", "fourth" => "4", "fifth" => "5", "sixth" => "6",
            "seventh" => "7", "eighth" => "8", "ninth" => "9", "tenth" => "10", "eleventh" => "11", "twelfth" => "12",
            _ => w
        }).ToList();

    /// <summary>Equal, or an "e" added or dropped in a long name ("Sedgewick"). Any other letter is another street.</summary>
    private static bool SameWord(string a, string b)
    {
        if (a == b) return true;
        if (Math.Abs(a.Length - b.Length) != 1 || Math.Min(a.Length, b.Length) < 6) return false;
        var (shorter, longer) = a.Length < b.Length ? (a, b) : (b, a);
        var i = 0;
        while (i < shorter.Length && shorter[i] == longer[i]) i++;
        return longer[i] == 'e' && shorter[i..] == longer[(i + 1)..];
    }

    private static bool InPlace(string place, string borough, string neighbourhood, string zip)
    {
        var zipTyped = Regex.Match(place, @"\b\d{5}\b").Value;
        var rest = Regex.Replace(place, @"\b(\d{5}( \d{4})?|usa|united states|ny)\b", " ");
        rest = string.Join(' ', rest.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var named = Boroughs.FirstOrDefault(b => Regex.IsMatch(rest, $@"\b{b}\b"));
        if (named is not null)
            return named == PropertyStore.Normalize(borough);
        if (rest is "new york" or "new york city" or "nyc")
            return rest != "new york" || PropertyStore.Normalize(borough) == "manhattan";
        if (rest.Length > 0)
            return Regex.Replace(rest, " new york$", "") == PropertyStore.Normalize(neighbourhood) || (zipTyped.Length > 0 && zipTyped == zip);
        return zipTyped.Length == 0 || zipTyped == zip;
    }

    /// <summary>Drop apartment/unit parts; GeoSearch works per building.</summary>
    // The unit word must stand alone ("Steinway" is not "ste") and be followed by something like a unit:
    // a number, a few letters, or "rear"/"basement" and the like.
    internal static string CleanAddress(string address)
    {
        // Pasted text brings look-alike spaces, dashes and apostrophes; the database only takes the plain ones.
        address = address.Normalize(System.Text.NormalizationForm.FormC);
        address = Regex.Replace(address, "[\\u200B-\\u200F\\u2060\\uFEFF]", "");
        address = Regex.Replace(address, "[\\u2010-\\u2015\\u2212]", "-");
        address = Regex.Replace(address, "[\\u2018\\u2019\\u02BC]", "'");
        address = Regex.Replace(address, @" ?[()] ?", ", ");   // "(4B)" is read like ", 4B,"
        address = Regex.Replace(address, "\\s+", " ");
        // "Route #46" is Route 46, not apartment 46.
        address = Regex.Replace(address, @"\b(route|rte|rt|highway|hwy|u\.?s\.?|cr|county road|county rd)\.?\s*#+\s*(?=\d)", "$1 ",
            RegexOptions.IgnoreCase);
        // Again until nothing changes: taking off a dash or a "Rear" can uncover another unit before it.
        string before;
        do
        {
            before = address;
            // A full stop must not hide "4B." or "Rear." from the patterns below.
            address = Regex.Replace(address, @"(?<=\d-?[a-z]|rear|front|basement|bsmt|penthouse|floor|fl|upstairs|downstairs)\.+" + PartEnds, "",
                RegexOptions.IgnoreCase);
            foreach (var unit in UnitParts)
                address = Regex.Replace(address, unit, "", RegexOptions.IgnoreCase);
            // A part between commas with no letter or number means nothing, and neither does a dash left at the end.
            address = Regex.Replace(address, @",[^,\p{L}\p{N}]*(?=,|$)", "");
            address = Regex.Replace(address, @"[\s,/-]+$", "").Trim();
            address = Regex.Replace(address, " {2,}", " ");
        }
        while (address != before);
        return address;
    }

    // The database refuses an address that still has one of these (check_property_content in supabase/schema.sql).
    // Both are tested against supabase/tests/unit_cases.tsv.
    private const string StreetTypes = "st|street|ave|av|avenue|road|rd|blvd|boulevard|place|pl|drive|dr|lane|ln|court|ct|terrace|ter|parkway|pkwy";
    private const string UnitWords = "rear|front|basement|bsmt|penthouse|ph";
    // "Route 4 B" and "County Road No. 5" are roads, not apartments.
    private const string NotRoadNumber = @"(?<!\b(?:route|rte|rt|highway|hwy|u\.?s|cr|county road|county rd)\.?)";
    private const string Places = "bronx|brooklyn|queens|manhattan|staten island|new york|new jersey|nj|ny";
    private const string PartEnds = @"(?=\s*(?:,|$)|\s+(?:" + Places + @")\b)";

    private static readonly string[] UnitParts =
    [
        // "Apt 4B", "Apt 4 B", "Unit No. 2", "#12"
        @"(?:[,\s/.-]+(?:apartment|apt|unit|unt|suite|ste)(?![a-z])\.?\s*(?:no\.?\s*)?#?\s*(?=[a-z-]*\d|[a-z]{1,3}(?![\w-])|front|rear|basement|bsmt|penthouse|ground|upper|lower|left|right|garden|top|attic|cellar)|[,\s]+#+\s*)[\w-]+(?:[ -][a-z](?=\s*(?:,|$)))?",
        // "3rd floor", "Top Floor", "PH2", "Flat 3", "Upstairs"
        @"[,\s/-]+(?:\d{1,2}(?:st|nd|rd|th)|top|ground|first|second|third|fourth|fifth|sixth|upper|lower|garden)\s+(?:floor|flr|fl)\b\.?",
        @"[,\s/-]+(?:ph\s?\d{1,2}[a-z]?|flat\s?\d{1,3}[a-z]?|upstairs|downstairs)\b",
        // "Floor 2", "Fl. 2", "Room 4"
        @"[,\s]+(?:floor|flr|fl|room|rm)\b\.?\s*(?:no\.?\s*)?\d{1,4}[a-z]?\b",
        // ", 4B", ", 4 B", ", No. 4", ", Basement Apartment" as a part of its own
        @"\s*,\s*(?:\d{1,4}(?:[\s-]?[a-z]|[a-z]{2})?|[a-z][\s-]?\d{1,3}|no\.?\s*\d{1,4}[a-z]?|(?:" + UnitWords + @")(?:\s+(?:apartment|apt|unit|suite|floor))?)" + PartEnds,
        // "Broadway 4B", "Main St - 4B", "Main St/4B". The house number itself and "Route 9W" stay.
        @"(?<=^\s*\S+\s.*)(?<!\b(?:route|rte|rt|highway|hwy|u\.?s|cr)\.?)(?:\s*[/,.-]\s*|\s+)\d{1,3}-?[a-z](?=\s*(?:,|$)|\s+(?:" + Places + @")\b|\s+\d{5}\b)",
        // "Sedgwick Ave 4B", "Water St Rear". "County Road 5 E" keeps its direction.
        @"(?<=\b(?:" + StreetTypes + @")\b\.?)\s+(?:\d{1,3}(?:-?[a-z]|\s[a-df-mo-rt-vx-z])|(?:" + UnitWords + @")(?:\s+(?:apartment|apt|unit|suite|floor))?)" + PartEnds,
        // "Main St - Rear", "Broadway/Basement"
        @"\s*[/-]\s*(?:" + UnitWords + @")(?:\s+(?:apartment|apt|unit|suite|floor))?" + PartEnds,
        // "3FL", "3 Fl"
        @"[,\s/-]+\d{1,2}\s?fl\b\.?" + PartEnds,
        // "Broadway Rear", "Park Ave South PH". "Ocean Front" is a street, so "front" isn't here.
        @"(?<=^\s*\S+\s+.*\S)\s+(?:rear|basement|bsmt|penthouse|ph)(?:\s+(?:apartment|apt|unit|suite|floor))?" + PartEnds,
        // "Broadway 4 B"
        @"(?<=^\s*\S+\s+.*[a-z'.])" + NotRoadNumber + @"\s+\d{1,3}\s[a-df-mo-rt-vx-z]" + PartEnds,
        // "Main St No. 4"
        @"(?<=\b(?:" + StreetTypes + @")\b\.?)(?<!\bcounty (?:road|rd)\.?)\s+no\.?\s*\d{1,4}[a-z]?" + PartEnds
    ];

    /// <summary>Plain letters, digits and address punctuation. Look-alike characters would make one building two.</summary>
    internal static bool HasOnlyAddressCharacters(string address) =>
        Regex.IsMatch(address, @"^[A-Za-z0-9 .,'/&:\u00C0-\u00D6\u00D8-\u00F6\u00F8-\u00FF-]*$");

    private static string? LeadingHouseNumber(string address)
    {
        var m = Regex.Match(address, @"^\s*(\d+(?:-\d+)?[A-Za-z]?)\b");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string NormalizeNumber(string? n) => (n ?? "").Replace("-", "").Trim().ToUpperInvariant();

    private static bool IsDigits(string s, int length) => s.Length == length && s.All(char.IsDigit);

    // ---------- 2. HPD violations ----------

    /// <param name="filter">SoQL condition selecting the building(s), e.g. <c>bbl='2028800017'</c> or <c>bin='2009171'</c>.
    /// Built only from validated all-digit ids.</param>
    private static async Task<ViolationSummary> GetViolationsAsync(string filter)
    {
        var since = DateTime.Today.AddYears(-3).ToString("yyyy-MM-dd'T'00:00:00", CultureInfo.InvariantCulture);

        var openByClassTask = SoqlAsync("wvxf-dwi5",
            ("$select", "class, count(*) AS n"),
            ("$where", $"{filter} AND violationstatus='Open'"),
            ("$group", "class"));
        var recentCountTask = SoqlAsync("wvxf-dwi5",
            ("$select", "count(*) AS n"),
            ("$where", $"{filter} AND inspectiondate>='{since}' AND class in ('A','B','C')"));
        var recentOpenTask = SoqlAsync("wvxf-dwi5",
            ("$select", "class, inspectiondate, novdescription"),
            ("$where", $"{filter} AND violationstatus='Open'"),
            ("$order", "inspectiondate DESC"),
            ("$limit", "3"));
        await Task.WhenAll(openByClassTask, recentCountTask, recentOpenTask);

        int OpenOf(string cls) => openByClassTask.Result
            .Where(r => Str(r, "class") == cls).Sum(r => Int(r, "n"));

        var recent = recentOpenTask.Result.Select(r => new ViolationItem(
            Str(r, "class") ?? "?",
            DateTime.TryParse(Str(r, "inspectiondate"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null,
            CleanViolationText(Str(r, "novdescription") ?? ""))).ToList();

        return new ViolationSummary(OpenOf("A"), OpenOf("B"), OpenOf("C"),
            recentCountTask.Result.Sum(r => Int(r, "n")), recent, OpenOf("I"));
    }

    /// <summary>"§ 27-2005 ADM CODE: REPAIR THE BROKEN..." → "Repair the broken..."</summary>
    public static string CleanViolationText(string text)
    {
        var t = text.Trim();
        // Some entries cite several sections one after another ("§ 27-2045 HMC, § 12-01 RCNY …"): take off each.
        for (var before = ""; t != before;)
        {
            before = t;
            t = LeadingCitation.Replace(t.TrimStart(',', ';', ' '), "").Trim();
        }
        t = Regex.Replace(t, @"\s+", " ").ToLowerInvariant();
        return t.Length == 0 ? text : char.ToUpperInvariant(t[0]) + t[1..];
    }

    private const string Section = @"\d+(?:[-.]\d+)*(?:\s*\(\s*[0-9A-Z]{1,3}\s*\))*";

    private const string Law = @"(?:(?:(?:ADM(?:IN)?\.?\s*CODE|HMC|MDL|RCNY|MULTIPLE DWELLING LAW)\b)|M[./]?\s?D\.?\s?LAW)";

    /// <summary>Section numbers, the law's name however it's abbreviated, and "and department rules" at the start.</summary>
    private static readonly Regex LeadingCitation = new(
        // "§ 27-…", "SECTION 27-…", "§ HMC", or a bare "27-2142(A) HMC"; any of them after a list letter "(B)".
        // The letter may also come straight before the law's name ("( C) MDL AND 28 RCNY").
        $@"^(?:(?:(?:\d{{3}}\s*)?\(\s*[A-Z]\s*\)\s*)?(?:§+|SECTIONS?(?=\s*\d)|(?=\d\d-\d{{3,4}}\S*\s*{Law}))" +
        $@"|(?:\d{{3}}\s*)?\(\s*[A-Z]\s*\)\s*(?={Law}))" +
        $@"(?:\s*{Section}(?:\s*(?:,|&|AND\b)\s*§?\s*{Section}|\s*;\s*\([0-9A-Z]{{1,3}}\))*)?" +
        @"(?:\s*,?\s*SUBD\.?\s*\d+)?" +
        $@"(?:\s*,?\s*{Law}(?:\s*(?:,|&|;|AND\b)\s*§?\s*{Section}\s*,?\s*{Law}(?:\s*§\s*{Section})?)*)?" +
        @"(?:\s*(?:AND|&)\s*DEP(?:ARTMEN)?T\.?\s*RULES\s*(?:AND|&)\s*REG(?:ULATION)?S?\b)?" +
        @"[\s.,:;\-]*",
        RegexOptions.IgnoreCase);

    // ---------- 3. 311 ----------

    private static async Task<(IReadOnlyList<ComplaintCount> Top, int Total)> Get311Async(string bbl)
    {
        var since = DateTime.Today.AddYears(-1).ToString("yyyy-MM-dd'T'00:00:00", CultureInfo.InvariantCulture);
        var rows = await SoqlAsync("erm2-nwe9",
            ("$select", "complaint_type, count(*) AS n"),
            ("$where", $"bbl='{bbl}' AND agency='HPD' AND created_date>='{since}'"),
            ("$group", "complaint_type"),
            ("$order", "n DESC"),
            ("$limit", "50"));

        var all = MergeComplaints(rows.Select(r => (Str(r, "complaint_type"), Int(r, "n"))));
        return (all.Take(5).ToList(), all.Sum(c => c.Count));
    }

    /// <summary>
    /// One entry per kind of complaint, most common first. The city writes the same kind both as
    /// "HEAT/HOT WATER" and "Heat/Hot Water", which the query counts separately.
    /// </summary>
    public static IReadOnlyList<ComplaintCount> MergeComplaints(IEnumerable<(string? Type, int Count)> rows) =>
        rows.GroupBy(r => ToSentence(r.Type ?? "Other"))
            .Select(g => new ComplaintCount(g.Key, g.Sum(r => r.Count)))
            .OrderByDescending(c => c.Count)
            .ThenBy(c => c.Type, StringComparer.Ordinal)
            .ToList();

    // ---------- 4. Registration (owner / managing agent) ----------

    private static async Task<BuildingRegistration?> GetRegistrationAsync(string filter, bool byLot)
    {
        var regs = await SoqlAsync("tesw-yqqr",
            ("$where", filter),
            ("$order", "lastregistrationdate DESC"),
            ("$limit", "20"));
        // A lot can hold several registered buildings; then nobody can say which owner is this one's.
        if (byLot && regs.Select(r => Str(r, "buildingid")).Distinct().Count() > 1)
            return null;
        var regId = regs.Select(r => Str(r, "registrationid")).FirstOrDefault();
        if (regId is null || !regId.All(char.IsDigit))
            return null;

        var contacts = await SoqlAsync("feu5-w2e2", ("$where", $"registrationid={regId}"));

        var ends = regs.Count > 0 ? Date(regs[0], "registrationenddate") : null;
        return SummarizeContacts(contacts) is { } summary
            ? summary with { RanOut = ends < DateTime.Today ? ends : null }
            : null;
    }

    private static readonly HashSet<string> FillerNames = new(StringComparer.Ordinal)
        { "NA", "NONE", "NOTAPPLICABLE", "OWNER", "SELF", "SELFMANAGED", "SELFMANAGEMENT", "SAMEASOWNER", "INDIVIDUAL", "OTHER", "NO", "LLC" };

    /// <summary>Registrations fill a company box they have nothing for with "N/A", "Self", a dash and the like.</summary>
    public static bool IsFillerName(string? name)
    {
        var letters = new string((name ?? "").ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        return letters.Length == 0 || letters.All(char.IsDigit) || FillerNames.Contains(letters);
    }

    /// <summary>
    /// Company names only. HPD also lists private people as owners and agents; the app says that a person is
    /// registered but never shows or keeps the name (App Store guideline 5.1.1(viii), and tenants' and owners' privacy).
    /// </summary>
    internal static BuildingRegistration? SummarizeContacts(IReadOnlyList<JsonElement> contacts)
    {
        var individual = false;

        string? CompanyFor(params string[] types)
        {
            foreach (var type in types)
                foreach (var c in contacts.Where(x => Str(x, "type") == type))
                {
                    var company = Str(c, "corporationname");
                    if (IsFillerName(company))
                        company = null;
                    if (type is "CorporateOwner" or "Agent" && !string.IsNullOrWhiteSpace(company))
                        return ToTitle(company);
                    if (!string.IsNullOrWhiteSpace($"{company}{Str(c, "firstname")}{Str(c, "lastname")}"))
                        individual = true;
                }
            return null;
        }

        var owner = CompanyFor("CorporateOwner", "IndividualOwner", "JointOwner");
        var agent = CompanyFor("Agent");
        return owner is null && agent is null && !individual ? null : new BuildingRegistration(owner, agent, individual);
    }

    // ---------- 5. Red flags: evictions, litigation, bedbugs, vacate orders, rats ----------

    /// <summary>Lot-wide red flags. Each source is optional: a failed query is marked unknown, never shown as "none".</summary>
    private static async Task<TenantRedFlags?> GetRedFlagsAsync(string bbl)
    {
        var since = DateTime.Today.AddYears(-3).ToString("yyyy-MM-dd'T'00:00:00", CultureInfo.InvariantCulture);

        var evictionsTask = OrNull(SoqlAsync("6z8x-wfk4",
            ("$select", "count(*) AS n, max(executed_date) AS last"),
            ("$where", $"bbl='{bbl}' AND executed_date>='{since}' AND " +
                       // Marshals write "Commercial" or just "C".
                       "(residential_commercial_ind IS NULL OR upper(residential_commercial_ind) NOT IN ('COMMERCIAL','C'))")));
        var litigationTask = OrNull(SoqlAsync("59kj-x8nc",
            ("$select", "casestatus, findingofharassment, caseopendate"),
            // CONH rows are owners applying for a "no harassment" certificate, not cases in court.
            ("$where", $"bbl='{bbl}' AND (casetype IS NULL OR casetype!='CONH')"),
            ("$order", "caseopendate DESC"),
            ("$limit", "500")));
        var bedbugTask = OrNull(SoqlAsync("wz6d-d3jb",
            ("$select", "building_id, filing_date, infested_dwelling_unit_count, of_dwelling_units"),
            ("$where", $"bbl='{bbl}'"),
            ("$order", "filing_date DESC"),
            ("$limit", "2000")));
        var vacateTask = OrNull(SoqlAsync("tb8q-a3ar",
            ("$select", "vacate_type, primary_vacate_reason, vacate_effective_date, actual_rescind_date"),
            ("$where", $"bbl='{bbl}'"),
            ("$order", "vacate_effective_date DESC"),
            ("$limit", "200")));
        // First visits and follow-ups only: the other rows record baiting and cleanup work.
        var rodentTask = OrNull(SoqlAsync("p937-wjvj",
            ("$select", "result, count(*) AS n, max(inspection_date) AS last"),
            ("$where", $"bbl='{bbl}' AND inspection_date>='{since}' AND inspection_type in ('Initial','Compliance')"),
            ("$group", "result")));
        // This dataset has no BBL column: borough, block and lot are separate, zero-padded text, and so is the date.
        var dobSince = DateTime.Today.AddYears(-3).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var buildingsTask = OrNull(SoqlAsync("6bgk-3dad",
            ("$select", "severity, bin, count(*) AS n, max(issue_date) AS last"),
            // Most lot numbers here have 4 digits like the BBL's, but some rows have 5.
            ("$where", $"boro='{bbl[..1]}' AND block='{bbl.Substring(1, 5)}' AND lot in ('{bbl[6..]}','0{bbl[6..]}') AND " +
                       $"ecb_violation_status='ACTIVE' AND issue_date>='{dobSince}' AND " +
                       "(violation_type IS NULL OR violation_type!='Signs')"),
            ("$group", "severity, bin")));
        await Task.WhenAll(evictionsTask, litigationTask, bedbugTask, vacateTask, rodentTask, buildingsTask);

        var ev = evictionsTask.Result?.FirstOrDefault() ?? default;
        var cases = (litigationTask.Result ?? []).Select(r => new LitigationRow(
            Str(r, "casestatus"), Str(r, "findingofharassment"), Date(r, "caseopendate"))).ToList();
        var litigation = SummarizeLitigations(cases, DateTime.Today);
        var bedbugs = LatestBedbugFiling((bedbugTask.Result ?? []).Select(r => (
            Str(r, "building_id"), Date(r, "filing_date"), Int(r, "infested_dwelling_unit_count"), Int(r, "of_dwelling_units"))));
        var vacates = vacateTask.Result is { } orders
            ? SummarizeVacates(orders.Select(r => new VacateRow(Str(r, "vacate_type"), Str(r, "primary_vacate_reason"),
                Date(r, "vacate_effective_date"), Date(r, "actual_rescind_date"))), DateTime.Today)
            : null;
        var rodents = rodentTask.Result is { } inspections
            ? SummarizeRodents(inspections.Select(r => (Str(r, "result"), Int(r, "n"), Date(r, "last"))))
            : null;

        return new TenantRedFlags(
            Int(ev, "n"), Date(ev, "last"),
            litigation.Open, litigation.Recent, litigation.Harassment,
            bedbugs.Infested, bedbugs.Units, bedbugs.FiledOn,
            rodents, vacates,
            evictionsTask.Result is not null, litigationTask.Result is not null, bedbugTask.Result is not null,
            LatestHarassmentCase(cases),
            buildingsTask.Result is { } summonses
                ? SummarizeBuildings(summonses.Select(r => (Str(r, "severity"), Int(r, "n"), Str(r, "last"), Str(r, "bin"))))
                : null);
    }

    /// <summary>How long an extra record source gets before the page goes ahead without it.</summary>
    private static readonly TimeSpan ExtraWait = TimeSpan.FromSeconds(12);

    private static async Task<List<JsonElement>?> OrNull(Task<List<JsonElement>> query)
    {
        try { return await query.WaitAsync(ExtraWait); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or TimeoutException) { return null; }
    }

    /// <summary>
    /// The city's data has a few impossible dates (years ahead), so a date more than two months away is left out.
    /// An order dated a few days ahead is real enough to show with its date.
    /// </summary>
    public static VacateSummary SummarizeVacates(IEnumerable<VacateRow> rows, DateTime today)
    {
        var list = rows.ToList();
        var open = list.Where(r => r.Rescinded is null).ToList();
        var whole = open.Where(r => r.Type?.StartsWith("Entire", StringComparison.OrdinalIgnoreCase) == true).ToList();
        DateTime? Dated(VacateRow r) => r.Effective <= today.AddDays(60) ? r.Effective : null;
        var latest = (whole.Count > 0 ? whole : open).OrderByDescending(Dated).FirstOrDefault();
        return new VacateSummary(
            open.Count,
            whole.Count > 0,
            string.IsNullOrWhiteSpace(latest?.Reason) ? null : latest.Reason.Trim(),
            latest is null ? null : Dated(latest),
            list.Count(r => r.Rescinded >= today.AddYears(-3)));
    }

    public static BuildingsSummary SummarizeBuildings(
        IEnumerable<(string? Severity, int Count, string? Latest, string? Bin)> rows)
    {
        var list = rows.ToList();
        var latest = list.Max(r => r.Latest);
        return new BuildingsSummary(
            list.Sum(r => r.Count),
            list.Where(r => r.Severity?.Trim() == "CLASS - 1").Sum(r => r.Count),
            DateTime.TryParseExact(latest, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null,
            list.Select(r => r.Bin).Where(b => b is not null && HasOwnBin(b)).Distinct().Count());
    }

    /// <summary>"Failed for Rat Activity" (with or without other reasons) is a rat finding; other failures aren't.</summary>
    public static RodentSummary SummarizeRodents(IEnumerable<(string? Result, int Count, DateTime? Last)> rows)
    {
        var list = rows.ToList();
        var rats = list.Where(r => r.Result?.Contains("Rat Activity", StringComparison.OrdinalIgnoreCase) == true).ToList();
        return new RodentSummary(list.Sum(r => r.Count), rats.Sum(r => r.Count), rats.Max(r => r.Last));
    }

    private static bool FoundHarassment(LitigationRow r) =>
        !string.IsNullOrWhiteSpace(r.HarassmentFinding) &&
        !r.HarassmentFinding.Trim().StartsWith("No", StringComparison.OrdinalIgnoreCase);

    /// <summary>When the latest case with a harassment finding was opened.</summary>
    public static DateTime? LatestHarassmentCase(IEnumerable<LitigationRow> rows) =>
        rows.Where(FoundHarassment).Max(r => r.Opened);

    /// <summary>Open cases, cases opened in the last 3 years, and whether HPD ever won a harassment finding.</summary>
    public static (int Open, int Recent, bool Harassment) SummarizeLitigations(IEnumerable<LitigationRow> rows, DateTime today)
    {
        var list = rows.ToList();
        var cutoff = today.AddYears(-3);
        return (
            // The city marks an unfinished case "PENDING".
            list.Count(r => string.Equals(r.Status?.Trim(), "PENDING", StringComparison.OrdinalIgnoreCase)),
            list.Count(r => r.Opened >= cutoff),
            // HPD records "No Harassment" or how the harassment finding was reached ("After Trial", "After Inquest").
            list.Any(FoundHarassment));
    }

    /// <summary>
    /// Each building files its own bedbug report once a year, not all on the same day, and some file the same one
    /// twice. Adds up each building's latest filing, leaving out buildings that haven't filed for over 18 months
    /// before the lot's newest. The date is the newest filing that reports bedbugs, else the newest of all.
    /// </summary>
    public static (int Infested, int? Units, DateTime? FiledOn) LatestBedbugFiling(
        IEnumerable<(string? Building, DateTime? FiledOn, int Infested, int Units)> rows)
    {
        var latest = rows.Where(r => r.FiledOn is not null)
            .GroupBy(r => r.Building)
            .Select(g => g.OrderByDescending(r => r.FiledOn!.Value.Date).ThenByDescending(r => r.Infested).First())
            .ToList();
        if (latest.Count == 0)
            return (0, null, null);
        var newest = latest.Max(r => r.FiledOn!.Value);
        var current = latest.Where(r => r.FiledOn >= newest.AddMonths(-18)).ToList();
        var units = current.Sum(r => r.Units);
        var reported = current.Where(r => r.Infested > 0).Max(r => r.FiledOn) ?? newest;
        return (current.Sum(r => r.Infested), units > 0 ? units : null, reported.Date);
    }

    // ---------- helpers ----------

    internal static async Task<List<JsonElement>> SoqlAsync(string dataset, params (string Key, string Value)[] query)
    {
        var qs = string.Join("&", query.Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value)}"));
        using var doc = await GetJsonAsync($"{OpenDataUrl}/{dataset}.json?{qs}");
        return doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
    }

    internal static async Task<JsonDocument> GetJsonAsync(string url)
    {
        var first = await Http.GetAsync(url);
        // The city's data service answers "busy" now and then; a second try a moment later usually works.
        if (IsBusy(first.StatusCode))
        {
            first.Dispose();
            await Task.Delay(700);
            first = await Http.GetAsync(url);
        }
        using var response = first;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonDocument.ParseAsync(stream);
    }

    public static bool IsBusy(System.Net.HttpStatusCode status) => (int)status is 429 or 502 or 503 or 504;

    internal static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ToString() : null;

    internal static int Int(JsonElement e, string name) =>
        double.TryParse(Str(e, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? (int)n : 0;

    internal static DateTime? Date(JsonElement e, string name) =>
        DateTime.TryParse(Str(e, name), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    internal static string ToTitle(string s) =>
        CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.Trim().ToLowerInvariant());

    private static string ToSentence(string s)
    {
        var t = s.Trim().ToLowerInvariant();
        return t.Length == 0 ? t : char.ToUpperInvariant(t[0]) + t[1..];
    }
}
