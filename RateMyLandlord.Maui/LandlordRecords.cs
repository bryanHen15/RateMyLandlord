using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace RateMyLandlord.Maui;

/// <summary>A landlord/management company name as it appears in HPD registrations (upper-cased), with its building count.</summary>
public record RegisteredName(string Name, int Buildings)
{
    public string DisplayName => NycPublicRecords.ToTitle(Name);
}

public record PortfolioBuilding(string Address, string Borough, string Bin, string Bbl, int OpenA, int OpenB, int OpenC,
    int OpenOrders = 0)
{
    public int Hazardous => OpenB + OpenC;
    public int OpenTotal => OpenA + OpenB + OpenC;
}

public record LandlordPortfolio(IReadOnlyList<string> Names, IReadOnlyList<PortfolioBuilding> Buildings, bool Truncated)
{
    public int OpenA => Buildings.Sum(b => b.OpenA);
    public int OpenB => Buildings.Sum(b => b.OpenB);
    public int OpenC => Buildings.Sum(b => b.OpenC);
    public int BuildingsWithHazards => Buildings.Count(b => b.Hazardous > 0);
    public double HazardousPerBuilding => Buildings.Count == 0 ? 0 : (double)(OpenB + OpenC) / Buildings.Count;
}

/// <summary>
/// Builds a landlord's NYC portfolio from HPD data:
///   Registration Contacts (feu5-w2e2)  company name → registration ids (Agent or CorporateOwner)
///   Registrations (tesw-yqqr)          registration id → building (BIN, address, borough/block/lot)
///   Violations (wvxf-dwi5)             open violations per BIN, by class
/// Names are matched case-insensitively. HPD data has typos ("MANAGMENT"), so the page also offers
/// similar registered names the user can add in.
/// </summary>
public static class LandlordRecords
{
    private const int MaxBuildings = 1000;
    private const int ChunkSize = 150;

    private static readonly ConcurrentDictionary<string, Task<List<RegisteredName>>> NameCache = new();
    private static readonly ConcurrentDictionary<string, Task<LandlordPortfolio>> PortfolioCache = new();

    private static readonly string[] Boroughs = ["", "Manhattan", "Bronx", "Brooklyn", "Queens", "Staten Island"];

    /// <summary>Upper-cased, punctuation-free form used to compare names ("M.H.R. Mgmt, Inc." → "MHR MGMT INC").</summary>
    public static string NormalizeName(string name) =>
        Regex.Replace(Regex.Replace(name.ToUpperInvariant(), @"[^A-Z0-9& ]", ""), @"\s+", " ").Trim();

    /// <summary>
    /// Registered names that start with the first two words of <paramref name="name"/>, most buildings first.
    /// e.g. "Douglas Elliman" → DOUGLAS ELLIMAN PROPERTY MANAGEMENT (441), DOUGLAS ELLIMAN (5), ...
    /// </summary>
    public static Task<List<RegisteredName>> FindRegisteredNamesAsync(string name)
    {
        var words = NormalizeName(name).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return Task.FromResult(new List<RegisteredName>());
        var prefix = string.Join(' ', words.Take(2));
        if (prefix.Length < 3 || NycPublicRecords.IsFillerName(name))
            return Task.FromResult(new List<RegisteredName>());

        if (NameCache.TryGetValue(prefix, out var existing) && (existing.IsFaulted || existing.IsCanceled)) // a timeout cancels
            NameCache.TryRemove(prefix, out _); // retry after a network error

        return NameCache.GetOrAdd(prefix, async p =>
        {
            // The city writes the same name with and without punctuation ("R.E.M.", "MAXWELL-KATES"), and it can't
            // strip it for us: ask for the letters in order with anything between, then compare them cleaned up.
            // The letters are only A-Z, 0-9 and '&', so they are safe inside the SoQL string literal.
            var letters = p.Replace(" ", "");
            // Short names match thousands that way, so the plain "starts with" is asked too and comes first.
            async Task<List<RegisteredName>> Ask(string like, string limit) => (await NycPublicRecords.SoqlAsync("feu5-w2e2",
                    ("$select", "upper(corporationname) AS name, count(distinct registrationid) AS n"),
                    ("$where", $"upper(corporationname) like '{like}' AND type in ('Agent','CorporateOwner')"),
                    ("$group", "upper(corporationname)"),
                    ("$order", "n DESC"),
                    ("$limit", limit)))
                .Select(r => new RegisteredName(NycPublicRecords.Str(r, "name") ?? "", NycPublicRecords.Int(r, "n")))
                .Where(r => MatchesPrefix(r.Name, letters))
                .ToList();

            var exact = Ask($"{p}%", "12");
            var loose = Ask($"{string.Join('%', letters.ToCharArray())}%", "200");
            await Task.WhenAll(exact, loose);
            return exact.Result.Concat(loose.Result)
                .DistinctBy(r => r.Name)
                .OrderByDescending(r => r.Buildings)
                .Take(12)
                .Concat(exact.Result)
                .DistinctBy(r => r.Name)
                .ToList();
        });
    }

    /// <summary>
    /// Whether two registered names are one company written differently: the same once punctuation and spaces are
    /// ignored. For longer names a closing "Inc" doesn't matter either.
    /// </summary>
    public static bool SameCompany(string first, string second)
    {
        static string Letters(string name) => NormalizeName(name).Replace(" ", "");
        static string Core(string letters) =>
            Regex.Replace(letters, "(INCORPORATED|INC)$", "") is { Length: >= 8 } core ? core : letters;
        return Core(Letters(first)) == Core(Letters(second));
    }

    /// <summary>Whether a registered name begins with these letters once punctuation and spaces are ignored.</summary>
    public static bool MatchesPrefix(string registered, string letters) =>
        !NycPublicRecords.IsFillerName(registered) &&
        NormalizeName(registered).Replace(" ", "").StartsWith(letters, StringComparison.Ordinal);

    /// <summary>All buildings registered to any of the given (upper-cased) names, with open violations per building.</summary>
    public static Task<LandlordPortfolio> GetPortfolioAsync(IReadOnlyCollection<string> registeredNames)
    {
        var names = registeredNames.Select(n => n.ToUpperInvariant()).Distinct().OrderBy(n => n).ToList();
        var key = string.Join("|", names);
        var task = PortfolioCache.GetOrAdd(key, _ => LoadPortfolioAsync(names));
        if (task.IsFaulted || task.IsCanceled)
        {
            PortfolioCache.TryRemove(key, out _);
            task = PortfolioCache.GetOrAdd(key, _ => LoadPortfolioAsync(names));
        }
        return task;
    }

    private static async Task<LandlordPortfolio> LoadPortfolioAsync(List<string> names)
    {
        if (names.Count == 0)
            return new LandlordPortfolio(names, [], false);

        // 1. registration ids for these names
        var nameList = string.Join(",", names.Select(n => $"'{n.Replace("'", "''")}'"));
        var contacts = await NycPublicRecords.SoqlAsync("feu5-w2e2",
            ("$select", "registrationid"),
            ("$where", $"upper(corporationname) in ({nameList}) AND type in ('Agent','CorporateOwner')"),
            ("$limit", "20000"));
        var regIds = contacts
            .Select(r => NycPublicRecords.Str(r, "registrationid"))
            .Where(id => id is not null && id.All(char.IsDigit))
            .Distinct()
            .ToList();
        var truncated = regIds.Count > MaxBuildings;
        regIds = regIds.Take(MaxBuildings).ToList();

        // 2. buildings for those registrations (chunked to keep URLs short). One that ran out over a year ago no
        // longer says who is responsible, as on the building page.
        var stillListed = DateTime.Today.AddYears(-1).ToString("yyyy-MM-dd'T'00:00:00", System.Globalization.CultureInfo.InvariantCulture);
        var buildingChunks = await Task.WhenAll(regIds.Chunk(ChunkSize).Select(chunk =>
            NycPublicRecords.SoqlAsync("tesw-yqqr",
                ("$select", "bin, boroid, block, lot, housenumber, streetname"),
                ("$where", $"registrationid in ({string.Join(",", chunk)}) AND " +
                           $"(registrationenddate IS NULL OR registrationenddate>='{stillListed}')"),
                ("$limit", "5000"))));

        var buildings = buildingChunks.SelectMany(c => c)
            .Select(r =>
            {
                var bin = NycPublicRecords.Str(r, "bin") ?? "";
                var boro = int.TryParse(NycPublicRecords.Str(r, "boroid"), out var b) && b is >= 1 and <= 5 ? b : 0;
                var bbl = boro == 0 ? "" :
                    $"{boro}{(NycPublicRecords.Str(r, "block") ?? "").PadLeft(5, '0')}{(NycPublicRecords.Str(r, "lot") ?? "").PadLeft(4, '0')}";
                var street = NycPublicRecords.ToTitle($"{NycPublicRecords.Str(r, "housenumber")} {NycPublicRecords.Str(r, "streetname")}");
                return (Bin: bin, Bbl: bbl, Borough: Boroughs[boro], Address: boro == 0 ? street : $"{street}, {Boroughs[boro]}");
            })
            .Where(x => x.Bin.Length == 7 && x.Bin.All(char.IsDigit))
            // A placeholder building number is shared by unrelated buildings, so those are told apart by lot and address.
            .DistinctBy(x => NycPublicRecords.HasOwnBin(x.Bin) ? x.Bin : $"{x.Bbl}|{x.Address}")
            .ToList();

        // 3. open violations per building
        var violationChunks = await Task.WhenAll(buildings.Where(x => NycPublicRecords.HasOwnBin(x.Bin)).Chunk(ChunkSize).Select(chunk =>
            NycPublicRecords.SoqlAsync("wvxf-dwi5",
                ("$select", "bin, class, count(*) AS n"),
                ("$where", $"violationstatus='Open' AND bin in ({string.Join(",", chunk.Select(x => $"'{x.Bin}'"))})"),
                ("$group", "bin, class"),
                ("$limit", "50000"))));

        var counts = violationChunks.SelectMany(c => c)
            .GroupBy(r => NycPublicRecords.Str(r, "bin") ?? "")
            .ToDictionary(
                g => g.Key,
                g => (A: g.Where(r => NycPublicRecords.Str(r, "class") == "A").Sum(r => NycPublicRecords.Int(r, "n")),
                      B: g.Where(r => NycPublicRecords.Str(r, "class") == "B").Sum(r => NycPublicRecords.Int(r, "n")),
                      C: g.Where(r => NycPublicRecords.Str(r, "class") == "C").Sum(r => NycPublicRecords.Int(r, "n")),
                      Orders: g.Where(r => NycPublicRecords.Str(r, "class") == "I").Sum(r => NycPublicRecords.Int(r, "n"))));

        // Under a placeholder number, only the entries on that building's own tax lot are its.
        var unnumbered = buildings.Where(x => !NycPublicRecords.HasOwnBin(x.Bin) && x.Bbl.Length == 10).ToList();
        var lotChunks = await Task.WhenAll(unnumbered.Chunk(ChunkSize).Select(chunk =>
            NycPublicRecords.SoqlAsync("wvxf-dwi5",
                ("$select", "bbl, class, count(*) AS n"),
                ("$where", $"violationstatus='Open' AND bin in ({string.Join(",", chunk.Select(x => $"'{x.Bin}'").Distinct())}) " +
                           $"AND bbl in ({string.Join(",", chunk.Select(x => $"'{x.Bbl}'").Distinct())})"),
                ("$group", "bbl, class"),
                ("$limit", "50000"))));
        var lotCounts = lotChunks.SelectMany(c => c)
            .GroupBy(r => NycPublicRecords.Str(r, "bbl") ?? "")
            .ToDictionary(
                g => g.Key,
                g => (A: g.Where(r => NycPublicRecords.Str(r, "class") == "A").Sum(r => NycPublicRecords.Int(r, "n")),
                      B: g.Where(r => NycPublicRecords.Str(r, "class") == "B").Sum(r => NycPublicRecords.Int(r, "n")),
                      C: g.Where(r => NycPublicRecords.Str(r, "class") == "C").Sum(r => NycPublicRecords.Int(r, "n")),
                      Orders: g.Where(r => NycPublicRecords.Str(r, "class") == "I").Sum(r => NycPublicRecords.Int(r, "n"))));

        // Two unnumbered addresses on one lot share that lot's count: give it to the first only, so totals don't double.
        var counted = new HashSet<string>();
        var portfolio = buildings
            .Select(x =>
            {
                var c = NycPublicRecords.HasOwnBin(x.Bin) ? counts.GetValueOrDefault(x.Bin)
                    : counted.Add(x.Bbl) ? lotCounts.GetValueOrDefault(x.Bbl) : default;
                return new PortfolioBuilding(x.Address, x.Borough, x.Bin, x.Bbl, c.A, c.B, c.C, c.Orders);
            })
            .OrderByDescending(b => b.OpenC)
            .ThenByDescending(b => b.OpenB)
            .ThenBy(b => b.Address)
            .ToList();

        return new LandlordPortfolio(names, portfolio, truncated);
    }
}
