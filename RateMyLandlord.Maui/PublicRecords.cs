using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RateMyLandlord.Maui;

public record BuildingMatch(string Label, string Address, string Borough, string Bbl, string Bin);

public record ViolationItem(string Class, DateTime? InspectionDate, string Description);

public record ViolationSummary(int OpenA, int OpenB, int OpenC, int LastThreeYears, IReadOnlyList<ViolationItem> RecentOpen)
{
    public int OpenTotal => OpenA + OpenB + OpenC;
}

public record OpenViolationCounts(int A, int B, int C)
{
    public int Total => A + B + C;
}

public record ComplaintCount(string Type, int Count);

public record BuildingRegistration(string? Owner, string? ManagingAgent, bool HasIndividual = false)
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
    TenantRedFlags? RedFlags = null);

/// <summary>Court and health records renters ask about most: evictions, HPD lawsuits, harassment findings, bedbugs.</summary>
public record TenantRedFlags(
    int Evictions3Years,
    DateTime? LastEviction,
    int OpenLitigations,
    int Litigations3Years,
    bool HarassmentFinding,
    int BedbugInfestedUnits,
    int? BedbugTotalUnits,
    DateTime? BedbugFiledOn)
{
    public bool HasEvictions => Evictions3Years > 0;
    public bool HasBedbugs => BedbugInfestedUnits > 0;
    public bool Any => HasEvictions || OpenLitigations > 0 || Litigations3Years > 0 || HarassmentFinding || HasBedbugs;
}

/// <summary>One row of HPD's Housing Litigations dataset, reduced to what the summary needs.</summary>
public record LitigationRow(string? Status, string? HarassmentFinding, DateTime? Opened);

/// <summary>
/// Looks up free NYC public housing data for an address, so buildings without tenant reviews
/// still have something useful to show:
///   1. NYC GeoSearch (Planning Labs)     address → BBL (tax lot) + BIN (building id)
///   2. HPD Housing Maintenance Violations (NYC Open Data, wvxf-dwi5)
///   3. 311 Service Requests, HPD agency only (erm2-nwe9)
///   4. HPD Multiple Dwelling Registrations + Contacts (tesw-yqqr, feu5-w2e2) → owner / managing agent
///   5. Red flags: marshal evictions (6z8x-wfk4), HPD housing litigations (59kj-x8nc), bedbug filings (wz6d-d3jb)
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
        CachedAsync(Cache, $"{scope}|{address}", () => LoadReportAsync(address, scope));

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
                return new OpenViolationCounts(Of("A"), Of("B"), Of("C"));
            }
            finally
            {
                SnapshotThrottle.Release();
            }
        });

    private static Task<BuildingMatch?> GeocodeCachedAsync(string address) =>
        CachedAsync(GeocodeCache, address, () => GeocodeAsync(address));

    /// <summary>One in-flight/finished task per address; failed lookups are retried next time.</summary>
    internal static Task<T> CachedAsync<T>(Dictionary<string, Task<T>> cache, string address, Func<Task<T>> load)
    {
        var key = address.Trim().ToLowerInvariant();
        lock (cache)
        {
            if (cache.TryGetValue(key, out var cached) && !cached.IsFaulted && !cached.IsCanceled)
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

        // HPD violations can be filtered per building (BIN) or per tax lot (BBL).
        // 311 only records the BBL, so complaints are always lot-wide.
        var violationFilter = scope == RecordScope.Building ? $"bin='{building.Bin}'" : $"bbl='{building.Bbl}'";

        // Only the violation queries depend on scope; the rest is cached per lot/building so
        // switching scope doesn't re-run the slow 311 query.
        var violations = GetViolationsAsync(violationFilter);
        var buildingsOnLot = CachedAsync(LotCountCache, building.Bbl, () => CountBuildingsOnLotAsync(building.Bbl));
        var complaints = CachedAsync(ComplaintsCache, building.Bbl, () => Get311Async(building.Bbl));
        var registration = CachedAsync(RegistrationCache, building.Bin, () => GetRegistrationAsync(building.Bin));
        var redFlags = CachedAsync(RedFlagsCache, building.Bbl, () => GetRedFlagsAsync(building.Bbl));
        await Task.WhenAll(violations, buildingsOnLot, complaints, registration, redFlags);

        return new PublicRecordReport(building, scope, buildingsOnLot.Result, violations.Result,
            complaints.Result.Top, complaints.Result.Total, registration.Result, redFlags.Result);
    }

    /// <summary>Distinct buildings on the lot that appear in HPD's records (1 for most addresses).</summary>
    private static async Task<int> CountBuildingsOnLotAsync(string bbl)
    {
        try
        {
            var rows = await SoqlAsync("wvxf-dwi5",
                ("$select", "count(distinct bin) AS b"),
                ("$where", $"bbl='{bbl}'"));
            return Math.Max(1, rows.Sum(r => Int(r, "b")));
        }
        catch (HttpRequestException)
        {
            return 1; // only used to decide whether to offer the toggle
        }
    }

    // ---------- 1. Geocoding ----------

    public static async Task<BuildingMatch?> GeocodeAsync(string address)
    {
        var cleaned = CleanAddress(address);
        var houseNumber = LeadingHouseNumber(cleaned);
        if (houseNumber is null)
            return null; // need a street number to identify a single building

        using var doc = await GetJsonAsync($"{GeoSearchUrl}?size=1&text={Uri.EscapeDataString(cleaned)}");
        if (!doc.RootElement.TryGetProperty("features", out var features) || features.GetArrayLength() == 0)
            return null;

        var props = features[0].GetProperty("properties");
        if (!props.TryGetProperty("addendum", out var addendum) || !addendum.TryGetProperty("pad", out var pad))
            return null;

        var bbl = pad.GetProperty("bbl").GetString() ?? "";
        var bin = pad.GetProperty("bin").GetString() ?? "";
        var matchedNumber = props.TryGetProperty("housenumber", out var hn) ? hn.GetString() : null;

        // GeoSearch falls back to "nearest thing on that street" for unknown addresses. Only accept
        // a result for the same house number, so we never show another building's records.
        if (!IsDigits(bbl, 10) || !IsDigits(bin, 7) || NormalizeNumber(matchedNumber) != NormalizeNumber(houseNumber))
            return null;

        var name = props.GetProperty("name").GetString() ?? cleaned;
        var borough = props.TryGetProperty("borough", out var b) ? b.GetString() ?? "" : "";
        var label = props.TryGetProperty("label", out var l) ? l.GetString() ?? name : name;
        var prettyAddress = $"{ToTitle(name)}, {borough}".TrimEnd(',', ' ');
        return new BuildingMatch(label.Replace(", USA", ""), prettyAddress, borough, bbl, bin);
    }

    /// <summary>Drop apartment/unit parts; GeoSearch works per building.</summary>
    // The unit word must stand alone ("Steinway" is not "ste") and be followed by something like a unit:
    // a number, a few letters, or "rear"/"basement" and the like.
    internal static string CleanAddress(string address) =>
        Regex.Replace(address,
            @"[,\s]+(?:(?:apartment|apt|unit|suite|ste)(?![a-z])\.?\s*#?\s*(?=[a-z-]*\d|[a-z]{1,3}(?![\w-])|front|rear|basement|bsmt|penthouse|ground|upper|lower|left|right|garden|top|attic|cellar)|#\s*)[\w-]+",
            "", RegexOptions.IgnoreCase).Trim();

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
            ("$where", $"{filter} AND inspectiondate>='{since}'"));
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
            recentCountTask.Result.Sum(r => Int(r, "n")), recent);
    }

    /// <summary>"§ 27-2005 ADM CODE: REPAIR THE BROKEN..." → "Repair the broken..."</summary>
    public static string CleanViolationText(string text)
    {
        var t = text.Trim();
        var colon = t.IndexOf(':');
        if (t.StartsWith('§') && colon is > 0 and < 160)
            t = t[(colon + 1)..];
        else
            t = Regex.Replace(t, @"^§[\d\s,.\-§()A-Z]*?(ADM CODE|HMC|MDL|RCNY)\s*", "");
        t = Regex.Replace(t.Trim(), @"\s+", " ").ToLowerInvariant();
        return t.Length == 0 ? text : char.ToUpperInvariant(t[0]) + t[1..];
    }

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

        var all = rows.Select(r => new ComplaintCount(ToSentence(Str(r, "complaint_type") ?? "Other"), Int(r, "n"))).ToList();
        return (all.Take(5).ToList(), all.Sum(c => c.Count));
    }

    // ---------- 4. Registration (owner / managing agent) ----------

    private static async Task<BuildingRegistration?> GetRegistrationAsync(string bin)
    {
        try
        {
            var regs = await SoqlAsync("tesw-yqqr",
                ("$where", $"bin='{bin}'"),
                ("$order", "lastregistrationdate DESC"),
                ("$limit", "1"));
            var regId = regs.Select(r => Str(r, "registrationid")).FirstOrDefault();
            if (regId is null || !regId.All(char.IsDigit))
                return null;

            var contacts = await SoqlAsync("feu5-w2e2", ("$where", $"registrationid={regId}"));

            return SummarizeContacts(contacts);
        }
        catch (HttpRequestException)
        {
            return null; // registration is a nice-to-have; don't fail the whole report
        }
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

    // ---------- 5. Red flags: evictions, litigation, bedbugs ----------

    /// <summary>Lot-wide red flags. Each source is optional: a failed query just leaves that part empty.</summary>
    private static async Task<TenantRedFlags?> GetRedFlagsAsync(string bbl)
    {
        var since = DateTime.Today.AddYears(-3).ToString("yyyy-MM-dd'T'00:00:00", CultureInfo.InvariantCulture);

        var evictionsTask = OrEmpty(SoqlAsync("6z8x-wfk4",
            ("$select", "count(*) AS n, max(executed_date) AS last"),
            ("$where", $"bbl='{bbl}' AND executed_date>='{since}' AND " +
                       "(residential_commercial_ind IS NULL OR upper(residential_commercial_ind)!='COMMERCIAL')")));
        var litigationTask = OrEmpty(SoqlAsync("59kj-x8nc",
            ("$select", "casestatus, findingofharassment, caseopendate"),
            ("$where", $"bbl='{bbl}'"),
            ("$order", "caseopendate DESC"),
            ("$limit", "500")));
        var bedbugTask = OrEmpty(SoqlAsync("wz6d-d3jb",
            ("$select", "filing_date, infested_dwelling_unit_count, of_dwelling_units"),
            ("$where", $"bbl='{bbl}'"),
            ("$order", "filing_date DESC"),
            ("$limit", "20")));
        await Task.WhenAll(evictionsTask, litigationTask, bedbugTask);

        var ev = evictionsTask.Result.FirstOrDefault();
        var litigation = SummarizeLitigations(litigationTask.Result.Select(r => new LitigationRow(
            Str(r, "casestatus"), Str(r, "findingofharassment"), Date(r, "caseopendate"))), DateTime.Today);
        var bedbugs = LatestBedbugFiling(bedbugTask.Result.Select(r => (
            Date(r, "filing_date"), Int(r, "infested_dwelling_unit_count"), Int(r, "of_dwelling_units"))));

        return new TenantRedFlags(
            Int(ev, "n"), Date(ev, "last"),
            litigation.Open, litigation.Recent, litigation.Harassment,
            bedbugs.Infested, bedbugs.Units, bedbugs.FiledOn);
    }

    private static async Task<List<JsonElement>> OrEmpty(Task<List<JsonElement>> query)
    {
        try { return await query; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException) { return []; }
    }

    /// <summary>Open cases, cases opened in the last 3 years, and whether HPD ever won a harassment finding.</summary>
    public static (int Open, int Recent, bool Harassment) SummarizeLitigations(IEnumerable<LitigationRow> rows, DateTime today)
    {
        var list = rows.ToList();
        var cutoff = today.AddYears(-3);
        return (
            list.Count(r => string.Equals(r.Status?.Trim(), "OPEN", StringComparison.OrdinalIgnoreCase)),
            list.Count(r => r.Opened >= cutoff),
            // HPD records "No Harassment" or how the harassment finding was reached ("After Trial", "After Inquest").
            list.Any(r => !string.IsNullOrWhiteSpace(r.HarassmentFinding) &&
                          !r.HarassmentFinding.Trim().StartsWith("No", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Buildings file one bedbug report a year; a lot with several buildings files several on the same date.
    /// Adds up the most recent filing date's rows.
    /// </summary>
    public static (int Infested, int? Units, DateTime? FiledOn) LatestBedbugFiling(IEnumerable<(DateTime? FiledOn, int Infested, int Units)> rows)
    {
        var dated = rows.Where(r => r.FiledOn is not null).ToList();
        if (dated.Count == 0)
            return (0, null, null);
        var latest = dated.Max(r => r.FiledOn!.Value).Date;
        var sameDay = dated.Where(r => r.FiledOn!.Value.Date == latest).ToList();
        var units = sameDay.Sum(r => r.Units);
        return (sameDay.Sum(r => r.Infested), units > 0 ? units : null, latest);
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
        using var response = await Http.GetAsync(url);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonDocument.ParseAsync(stream);
    }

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
