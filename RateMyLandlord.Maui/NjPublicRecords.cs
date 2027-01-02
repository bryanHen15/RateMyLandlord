using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RateMyLandlord.Maui;

/// <param name="Address">Address to show and save, with the house number as the renter typed it.</param>
/// <param name="MatchedTo">What the state's geocoder matched, e.g. "35 Bloomfield Street, Hoboken, NJ 07030".</param>
/// <param name="IsExact">True for a known address point; false when the position is estimated along the street.</param>
public record NjBuilding(string Address, string MatchedTo, bool IsExact, double Longitude, double Latitude, string? Block, string? Lot);

/// <summary>Tax-parcel facts for a building. Each one is null when the state's record leaves it blank.</summary>
public record NjPropertyFacts(string? PropertyType, int? YearBuilt, int? Homes, string Block, string Lot, string? Town = null, string? County = null)
{
    public bool HasDetails => PropertyType is not null || YearBuilt is not null || Homes is not null;
}

/// <param name="Facts">Null when no parcel could be tied to the address.</param>
/// <param name="FactsFailed">The parcel service couldn't be reached, so missing facts don't mean "no record".</param>
public record NjPropertyReport(NjBuilding Building, NjPropertyFacts? Facts, bool FactsFailed = false);

/// <summary>One row of the statewide parcel layer. Condo buildings have one row per unit plus a "common element" row.</summary>
public record NjParcelRow(string? PropertyClass, int Dwellings, int YearBuilt, string? Qualifier);

/// <summary>
/// New Jersey address and building lookup, from two free NJ Office of GIS services (no API keys):
///   1. NJ_Geocode                 address → location, tax block and lot
///   2. Parcels + MOD-IV composite  tax parcel → property type, year built, homes
/// The state removes owner names from the parcel data (Daniel's Law). Its housing inspections can be searched
/// on the website below but aren't offered as data, so violations aren't shown in the app.
/// </summary>
public static class NjPublicRecords
{
    /// <summary>Placeholder landlord for a looked-up NJ building; the renter fills in the real name when reviewing.</summary>
    public const string UnknownLandlord = "Landlord not listed";

    /// <summary>The Department of Community Affairs' public search: inspections and violations of apartment buildings.</summary>
    public const string InspectionSearchUrl = "https://serviceportal.dca.nj.gov/ultra-bhi-home/ultra-bhi-propertysearch/";

    private const string GeocodeUrl = "https://geo.nj.gov/arcgis/rest/services/Tasks/NJ_Geocode/GeocodeServer";
    private const string ParcelsUrl = "https://services2.arcgis.com/XVOqAjTOJ5P6ngMu/arcgis/rest/services/Parcels_Composite_NJ_WM/FeatureServer/0/query";

    private static readonly Dictionary<string, Task<NjBuilding?>> GeocodeCache = new();
    private static readonly Dictionary<string, Task<NjPropertyFacts?>> FactsCache = new();

    // ---------- Lookup ----------

    /// <summary>The NJ building at this address, or null unless number, street and town (or ZIP) all match. Cached per session.</summary>
    public static Task<NjBuilding?> FindBuildingAsync(string address) =>
        NycPublicRecords.CachedAsync(GeocodeCache, address, async () =>
        {
            if (AddressRegion.HouseNumber(address) is null)
                return null;
            using var doc = await GetArcGisAsync($"{GeocodeUrl}/findAddressCandidates?f=json&outFields=*&outSR=4326&maxLocations=10" +
                                                 $"&SingleLine={Uri.EscapeDataString(NycPublicRecords.CleanAddress(address))}");
            return PickCandidate(address, doc.RootElement);
        });

    public static async Task<NjPropertyReport> GetReportAsync(NjBuilding building)
    {
        // An estimated position can land on a neighbor's lot, so only exact matches get building facts.
        if (!building.IsExact || building.Block is null || building.Lot is null)
            return new NjPropertyReport(building, null);
        try
        {
            var facts = await NycPublicRecords.CachedAsync(FactsCache, building.MatchedTo, () => LoadFactsAsync(building));
            return new NjPropertyReport(building, facts);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            return new NjPropertyReport(building, null, FactsFailed: true);
        }
    }

    /// <summary>Full NJ addresses that fit a number and street typed without a usable town.</summary>
    public static async Task<IReadOnlyList<string>> SuggestAsync(string address)
    {
        if (AddressRegion.HouseNumber(address) is null)
            return [];
        using var doc = await GetArcGisAsync($"{GeocodeUrl}/suggest?f=json&maxSuggestions=10" +
                                             $"&text={Uri.EscapeDataString(NycPublicRecords.CleanAddress(address))}");
        return PickSuggestions(address, doc.RootElement);
    }

    private static async Task<NjPropertyFacts?> LoadFactsAsync(NjBuilding b)
    {
        const string fields = "COUNTY,MUN_NAME,PCLBLOCK,PCLLOT,PCLQCODE,PROP_CLASS,DWELL,YR_CONSTR";
        var point = string.Create(CultureInfo.InvariantCulture, $"{b.Longitude},{b.Latitude}");
        using var at = await GetArcGisAsync($"{ParcelsUrl}?f=json&returnGeometry=false&outFields={fields}&inSR=4326" +
                                            $"&geometryType=esriGeometryPoint&spatialRel=esriSpatialRelIntersects&geometry={point}");

        // The parcel under the point must be the block and lot the geocoder gave for this address.
        var parcel = Rows(at.RootElement).FirstOrDefault(r => Text(r, "PCLBLOCK") == b.Block && Text(r, "PCLLOT") == b.Lot);
        if (Text(parcel, "MUN_NAME") is not { } town || Text(parcel, "COUNTY") is not { } county)
            return null;

        // Condo units are separate rows on the same lot, not all of them under the point.
        // The county matters: several township names are used in more than one.
        var where = $"COUNTY='{Escape(county)}' AND MUN_NAME='{Escape(town)}' AND " +
                    $"PCLBLOCK='{Escape(b.Block!)}' AND PCLLOT='{Escape(b.Lot!)}'";
        using var lot = await GetArcGisAsync($"{ParcelsUrl}?f=json&returnGeometry=false&outFields={fields}&where={Uri.EscapeDataString(where)}");
        var rows = Rows(lot.RootElement).Select(r => new NjParcelRow(
            Text(r, "PROP_CLASS"), NycPublicRecords.Int(r, "DWELL"), NycPublicRecords.Int(r, "YR_CONSTR"), Text(r, "PCLQCODE")));
        return Summarize(rows, b.Block!, b.Lot!) is { } facts ? facts with { Town = town, County = county } : null;
    }

    // ---------- The state's inspection search ----------

    /// <summary>
    /// What to type in the state's "Street Address" box: "115 Bloomfield Street, …" → "115 Bloomfield". The state abbreviates
    /// some street types and spells out others, so the type is left off. A street name alone matches too many buildings.
    /// </summary>
    public static string StateSearchStreet(NjBuilding building)
    {
        var words = building.Address.Split(',')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var end = words.Count;
        if (end > 1 && Directions.Contains(words[end - 1].TrimEnd('.')))
            end--;
        // Keep at least the number and one word of the name ("12 Court Street" → "12 Court").
        return end > 2 && StreetTypes.Contains(words[end - 1].TrimEnd('.'))
            ? string.Join(' ', words.Take(end - 1))
            : string.Join(' ', words);
    }

    /// <summary>The parcel's town exactly as the state's Municipality list shows it, e.g. "HOBOKEN CITY".</summary>
    public static string? StateSearchTown(NjPropertyFacts? facts)
    {
        if (facts?.Town is not { } town)
            return null;
        if (StateTownNames.TryGetValue($"{facts.County}|{town}", out var name) || StateTownNames.TryGetValue(town, out name))
            return name;
        return town.Replace("CITY CITY", "CITY");
    }

    /// <summary>
    /// Towns the state's Municipality list spells differently from the parcel data. Township names used in more
    /// than one county are keyed with the county, and the list tells them apart with a letter.
    /// </summary>
    private static readonly Dictionary<string, string> StateTownNames = new()
    {
        ["UNION CITY CITY"] = "UNION CITY (H)",
        ["ESTELL MANOR CITY"] = "ESTELLE MANOR CITY",
        ["E RUTHERFORD BORO"] = "EAST RUTHERFORD BORO",
        ["FAIRLAWN BORO"] = "FAIR LAWN BORO",
        ["HASBROUCK HGHTS BORO"] = "HASBROUCK HEIGHTS BORO",
        ["RIVEREDGE BORO"] = "RIVER EDGE BORO",
        ["RIVERVALE TWP"] = "RIVER VALE TWP",
        ["SO HACKENSACK TWP"] = "SOUTH HACKENSACK TWP",
        ["UPPER SADDLE RIV BORO"] = "UPPER SADDLE RIVER BORO",
        ["WOOD RIDGE BORO"] = "WOOD-RIDGE BORO",
        ["MT HOLLY TWP"] = "MOUNT HOLLY TWP",
        ["MT LAUREL TWP"] = "MOUNT LAUREL TWP",
        ["NO HANOVER TWP"] = "NORTH HANOVER TWP",
        ["CHERRY HILL TWNSHP"] = "CHERRY HILL TWP",
        ["HI NELLA BORO"] = "HI-NELLA BORO",
        ["WOODLYNNE BORO"] = "WOOD-LYNNE BORO",
        ["BELLEVILLE TWP"] = "BELLEVILLE TOWN",
        ["BLOOMFIELD TWP"] = "BLOOMFIELD TOWN",
        ["CALDWELL BORO TWP"] = "CALDWELL BORO",
        ["ESSEX FELLS TWP"] = "ESSEX FELLS BORO",
        ["IRVINGTON TWP"] = "IRVINGTON TOWN",
        ["MONTCLAIR TWP"] = "MONTCLAIR TOWN",
        ["NORTH CALDWELL TWP"] = "NORTH CALDWELL BORO",
        ["NUTLEY TWP"] = "NUTLEY TOWN",
        ["ORANGE CITY TWP"] = "ORANGE CITY",
        ["SOUTH ORANGE VILLAGE TW"] = "SOUTH ORANGE VILLAGE",
        ["VERONA TWP"] = "VERONA BORO",
        ["WEST CALDWELL TWP"] = "WEST CALDWELL BORO",
        ["WEST ORANGE TWP"] = "WEST ORANGE TOWN",
        ["SO HARRISON TWP"] = "SOUTH HARRISON TWP",
        ["PRINCETON"] = "PRINCETON-CONSOLIDATED",
        ["SPRING LAKE HEIGHTS BOR"] = "SPRING LAKE HEIGHTS BORO",
        ["DOVER TOWN"] = "DOVER",
        ["PARSIPPANY TR HLS TWP"] = "PARSIPPANY-TROY HILLS TWP",
        ["PT PLEASANT BEACH BORO"] = "POINT PLEASANT BEACH BORO",
        ["TOMS RIVER TWP"] = "TOMS RIVER",
        ["WOODLAND PARK BORO"] = "WOODLAND PARK",
        ["CARNEYS POINT TOWNSHIP"] = "CARNEYS POINT TWP",
        ["ALLOWAY TOWNSHIP"] = "ALLOWAY TWP",
        ["LOWER ALLOWAY CREEK TWP"] = "LOWER ALLOWAYS CREEK TWP",
        ["PEAPACK GLADSTONE BORO"] = "PEAPACK-GLADSTONE BORO",
        ["SO BOUND BROOK BORO"] = "SOUTH BOUND BROOK BORO",
        ["ATLANTIC|HAMILTON TWP"] = "HAMILTON TWP (A)",
        ["MERCER|HAMILTON TWP"] = "HAMILTON TWP (M)",
        ["BERGEN|WASHINGTON TWP"] = "WASHINGTON TWP (BE)",
        ["BURLINGTON|WASHINGTON TWP"] = "WASHINGTON TWP (BU)",
        ["GLOUCESTER|WASHINGTON TWP"] = "WASHINGTON TWP (G)",
        ["MORRIS|WASHINGTON TWP"] = "WASHINGTON TWP (M)",
        ["WARREN|WASHINGTON TWP"] = "WASHINGTON TWP (W)",
        ["BURLINGTON|MANSFIELD TWP"] = "MANSFIELD TWP (B)",
        ["WARREN|MANSFIELD TWP"] = "MANSFIELD TWP (W)",
        ["BURLINGTON|SPRINGFIELD TWP"] = "SPRINGFIELD TWP (B)",
        ["UNION|SPRINGFIELD TWP"] = "SPRINGFIELD TWP (U)",
        ["CUMBERLAND|FAIRFIELD TWP"] = "FAIRFIELD TWP (C)",
        ["ESSEX|FAIRFIELD TWP"] = "FAIRFIELD TWP (E)",
        ["CUMBERLAND|GREENWICH TWP"] = "GREENWICH TWP (C)",
        ["GLOUCESTER|GREENWICH TWP"] = "GREENWICH TWP (G)",
        ["WARREN|GREENWICH TWP"] = "GREENWICH TWP (W)",
        ["CUMBERLAND|HOPEWELL TWP"] = "HOPEWELL TWP (C)",
        ["MERCER|HOPEWELL TWP"] = "HOPEWELL TWP (M)",
        ["CUMBERLAND|LAWRENCE TWP"] = "LAWRENCE TWP (C)",
        ["MERCER|LAWRENCE TWP"] = "LAWRENCE TWP (M)",
        ["GLOUCESTER|FRANKLIN TWP"] = "FRANKLIN TWP (G)",
        ["HUNTERDON|FRANKLIN TWP"] = "FRANKLIN TWP (H)",
        ["SOMERSET|FRANKLIN TWP"] = "FRANKLIN TWP (S)",
        ["WARREN|FRANKLIN TWP"] = "FRANKLIN TWP (W)",
        ["GLOUCESTER|MONROE TWP"] = "MONROE TWP (G)",
        ["MIDDLESEX|MONROE TWP"] = "MONROE TWP (M)",
        ["HUNTERDON|UNION TWP"] = "UNION TWP (H)",
        ["UNION|UNION TWP"] = "UNION TWP (U)",
        ["MONMOUTH|OCEAN TWP"] = "OCEAN TWP (M)",
        ["OCEAN|OCEAN TWP"] = "OCEAN TWP (O)",
    };

    private static readonly HashSet<string> StreetTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Street", "St", "Avenue", "Ave", "Road", "Rd", "Boulevard", "Blvd", "Place", "Pl", "Drive", "Dr",
        "Court", "Ct", "Lane", "Ln", "Terrace", "Ter", "Parkway", "Pkwy", "Circle", "Cir", "Highway", "Hwy", "Way"
    };

    private static readonly HashSet<string> Directions = new(StringComparer.OrdinalIgnoreCase)
    {
        "North", "South", "East", "West", "N", "S", "E", "W"
    };

    // ---------- Parsing (pure, covered by tests) ----------

    /// <summary>
    /// The geocoder answers with its nearest guess (another town, "Ave" vs "Parkway"), so only accept a
    /// result whose house number, street and town all agree with what was typed.
    /// </summary>
    public static NjBuilding? PickCandidate(string typed, JsonElement response)
    {
        var number = AddressRegion.HouseNumber(typed);
        if (number is null || !response.TryGetProperty("candidates", out var candidates))
            return null;
        var wanted = AddressRegion.StreetAndTown(typed);
        var zip = AddressRegion.Zip(typed);

        var matches = new List<(bool SameNumber, NjBuilding Building)>();
        foreach (var candidate in candidates.EnumerateArray())
        {
            if (!candidate.TryGetProperty("attributes", out var a) || !candidate.TryGetProperty("location", out var location))
                continue;
            var type = Text(a, "Addr_type");
            var found = Text(a, "AddNum");
            if (type is not ("PointAddress" or "StreetAddress" or "StreetAddressExt") || found is null || !NumberMatches(number, found))
                continue;

            var full = Text(a, "StAddr") ?? "";
            var street = full.StartsWith(found, StringComparison.OrdinalIgnoreCase) ? full[found.Length..].Trim() : full;
            var city = Text(a, "City") ?? "";
            var postal = Text(a, "Postal") ?? "";
            var townMatches = wanted == AddressRegion.Normalize($"{street} {city}");
            var zipMatches = zip is not null && zip == postal && wanted == AddressRegion.Normalize(street);
            if (street.Length == 0 || city.Length == 0 || !(townMatches || zipMatches))
                continue;

            var rest = $"{street}, {city}, NJ {postal}".TrimEnd();
            matches.Add((SameNumber(number, found), new NjBuilding(
                $"{number} {rest}", $"{found} {rest}", type == "PointAddress",
                location.GetProperty("x").GetDouble(), location.GetProperty("y").GetDouble(),
                Text(a, "Addr_Block"), Text(a, "Addr_Lot"))));
        }
        return matches.OrderByDescending(m => m.SameNumber).ThenByDescending(m => m.Building.IsExact)
            .Select(m => m.Building).FirstOrDefault();
    }

    /// <summary>"35 Bloomfield Street, Hoboken, NJ, 07030" → the same address with the typed number, e.g. "11-35 Bloomfield …".</summary>
    public static IReadOnlyList<string> PickSuggestions(string typed, JsonElement response)
    {
        var number = AddressRegion.HouseNumber(typed);
        if (number is null || !response.TryGetProperty("suggestions", out var suggestions))
            return [];
        return suggestions.EnumerateArray()
            .Select(s => Text(s, "text") ?? "")
            .Where(t => AddressRegion.HouseNumber(t) is { } found && NumberMatches(number, found))
            .Select(t => number + " " + Regex.Replace(t[AddressRegion.HouseNumber(t)!.Length..].Trim(), @"NJ,\s*(\d{5})", "NJ $1"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToList();
    }

    /// <summary>Same number, or either end of a range such as "11-35" (one building with several street numbers).</summary>
    public static bool NumberMatches(string typed, string found)
    {
        if (SameNumber(typed, found))
            return true;
        var ends = typed.Split('-');
        return ends.Length == 2 && ends.Any(e => SameNumber(e, found));
    }

    private static bool SameNumber(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    public static NjPropertyFacts? Summarize(IEnumerable<NjParcelRow> parcels, string block, string lot)
    {
        var rows = parcels.ToList();
        if (rows.Count == 0)
            return null;

        // 15F "common element" rows describe a condo's shared areas, not its homes.
        var main = rows.Where(r => r.PropertyClass != "15F").ToList();
        var residential = main.Where(r => r.PropertyClass is "2" or "4C").ToList();
        var condoUnits = residential.Count(r => r.Qualifier?.StartsWith('C') == true);
        var classes = main.Select(r => r.PropertyClass).Distinct().ToList();

        string? type = condoUnits > 1 ? "Condo building" : classes.Count != 1 ? null : classes[0] switch
        {
            "1" => "Vacant land",
            "2" => "Residential (1–4 homes)",
            "4A" => "Commercial",
            "4B" => "Industrial",
            "4C" => "Apartment building",
            _ => null
        };
        // Other classes fill the dwelling count with placeholders, so only trust it on housing.
        // An apartment building has at least five; a smaller number there is a placeholder, so say nothing.
        var homes = residential.Any(r => r.PropertyClass == "4C" && r.Dwellings < 5) ? 0 : residential.Sum(r => r.Dwellings);
        var year = main.Where(r => r.YearBuilt is > 1600 and < 2200)
            .GroupBy(r => r.YearBuilt).OrderByDescending(g => g.Count()).Select(g => (int?)g.Key).FirstOrDefault();
        return new NjPropertyFacts(type, year, homes > 0 ? homes : null, block, lot);
    }

    // ---------- helpers ----------

    /// <summary>ArcGIS reports errors as HTTP 200 with an "error" body; surface those as failed requests.</summary>
    private static async Task<JsonDocument> GetArcGisAsync(string url)
    {
        var doc = await NycPublicRecords.GetJsonAsync(url);
        if (!doc.RootElement.TryGetProperty("error", out var error))
            return doc;
        var message = error.ToString();
        doc.Dispose();
        throw new HttpRequestException($"NJ GIS service error: {message}");
    }

    private static IEnumerable<JsonElement> Rows(JsonElement response) =>
        response.TryGetProperty("features", out var features)
            ? features.EnumerateArray().Select(f => f.GetProperty("attributes"))
            : [];

    private static string? Text(JsonElement e, string name) =>
        NycPublicRecords.Str(e, name)?.Trim() is { Length: > 0 } s ? s : null;

    private static string Escape(string value) => value.Replace("'", "''");
}
