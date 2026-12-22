using System.Text.Json;
using System.Text.RegularExpressions;

namespace RateMyLandlord.Maui;

/// <summary>Reads the state, town and house number out of a typed address.</summary>
public static class AddressRegion
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string End = @"[,\s]*(?:\d{5}(?:-\d{4})?)?[,\s]*(?:USA)?[,\s]*$";

    // Only the end of the address counts, so "New Jersey Ave, Brooklyn" stays in New York.
    private static readonly Regex NewJersey = new(@"[,\s](?:NJ|N\.J\.|New\s+Jersey)" + End + @"|\b0[78]\d{3}(?:-\d{4})?[,\s]*(?:USA)?\s*$", Options);
    private static readonly Regex NewYork = new(
        @"[,\s](?<!\bWest\s)(?:Bronx|Brooklyn|Queens|Manhattan|Staten\s+Island|New\s+York(?:\s+City)?|NYC|NY|N\.Y\.)" + End +
        @"|\b1[01]\d{3}(?:-\d{4})?[,\s]*(?:USA)?\s*$", Options);
    private static readonly Regex StateAndZip = new(@"[,\s]+(?:NJ|N\.J\.|New\s+Jersey)" + End + @"|[,\s]+\d{5}(?:-\d{4})?[,\s]*(?:USA)?\s*$", Options);
    private static readonly Regex Number = new(@"^\s*(\d+(?:-\d+)?[A-Za-z]?)\b", Options);

    /// <summary>Neighborhoods in New York City that share a name with a New Jersey town.</summary>
    private static readonly HashSet<string> SharedNames = ["RIDGEWOOD", "RIVERDALE"];

    private static readonly Dictionary<string, string> Abbreviations = new()
    {
        ["STREET"] = "ST", ["SAINT"] = "ST", ["AVENUE"] = "AVE", ["AV"] = "AVE", ["BOULEVARD"] = "BLVD", ["ROAD"] = "RD",
        ["DRIVE"] = "DR", ["LANE"] = "LN", ["COURT"] = "CT", ["PLACE"] = "PL", ["TERRACE"] = "TER", ["PARKWAY"] = "PKWY",
        ["HIGHWAY"] = "HWY", ["CIRCLE"] = "CIR", ["SQUARE"] = "SQ", ["TURNPIKE"] = "TPKE", ["PLAZA"] = "PLZ",
        ["NORTH"] = "N", ["SOUTH"] = "S", ["EAST"] = "E", ["WEST"] = "W", ["MOUNT"] = "MT", ["FORT"] = "FT",
        ["FIRST"] = "1ST", ["SECOND"] = "2ND", ["THIRD"] = "3RD", ["FOURTH"] = "4TH", ["FIFTH"] = "5TH",
        ["SIXTH"] = "6TH", ["SEVENTH"] = "7TH", ["EIGHTH"] = "8TH", ["NINTH"] = "9TH", ["TENTH"] = "10TH"
    };

    private static readonly HashSet<string> StreetEndings = ["ST", "AVE", "BLVD", "RD", "DR", "LN", "CT", "PL", "TER", "PKWY", "HWY"];

    public static bool IsNewJersey(string address) => NewJersey.IsMatch(address);

    public static bool IsNewYork(string address) => !IsNewJersey(address) && NewYork.IsMatch(address);

    /// <summary>No state given, but something that could be a New Jersey town follows the street.</summary>
    public static bool MayNameNewJerseyTown(string address)
    {
        if (IsNewJersey(address) || IsNewYork(address))
            return false;
        var words = StreetAndTown(address).Split(' ');
        return words.Length > 2 && !StreetEndings.Contains(words[^1]) && !SharedNames.Contains(words[^1]);
    }

    public static string? HouseNumber(string address) =>
        Number.Match(address) is { Success: true } m ? m.Groups[1].Value : null;

    public static string? Zip(string address) =>
        Regex.Match(address, @"\b(\d{5})(?:-\d{4})?[,\s]*(?:USA)?\s*$", Options) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>"11-35 Bloomfield Street, Hoboken, NJ 07030" → "BLOOMFIELD ST HOBOKEN", for comparing addresses.</summary>
    public static string StreetAndTown(string address) =>
        Normalize(StateAndZip.Replace(Number.Replace(NycPublicRecords.CleanAddress(address), ""), ""));

    /// <summary>Upper case, no punctuation, common words abbreviated the same way.</summary>
    public static string Normalize(string text) =>
        string.Join(' ', Regex.Split(text.ToUpperInvariant().Replace("'", "").Replace(".", ""), "[^A-Z0-9]+")
            .Where(w => w.Length > 0)
            .Select(w => Abbreviations.GetValueOrDefault(w, w)));
}

/// <summary>At most one of <paramref name="Nyc"/> and <paramref name="Nj"/> is set; with neither, there may be NJ addresses to offer.</summary>
public record LookupResult(PublicRecordReport? Nyc = null, NjPropertyReport? Nj = null, IReadOnlyList<string>? NjSuggestions = null)
{
    public bool Found => Nyc is not null || Nj is not null;
}

/// <summary>Sends an address to New York City's or New Jersey's records, whichever it belongs to.</summary>
public static class PublicRecordLookup
{
    /// <param name="suggest">Also look for NJ addresses that fit when nothing matches.</param>
    public static async Task<LookupResult> FindAsync(string address, RecordScope scope = RecordScope.Lot, bool suggest = false)
    {
        if (await FindNewJerseyAsync(address) is { } building)
            return new LookupResult(Nj: await NjPublicRecords.GetReportAsync(building));

        if (!AddressRegion.IsNewJersey(address) && await NycPublicRecords.GetReportAsync(address, scope) is { } report)
            return new LookupResult(Nyc: report);

        if (!suggest || AddressRegion.IsNewYork(address))
            return new LookupResult();
        try
        {
            return new LookupResult(NjSuggestions: await NjPublicRecords.SuggestAsync(address));
        }
        catch (Exception ex) when (IsNetworkError(ex) && !AddressRegion.IsNewJersey(address))
        {
            return new LookupResult(); // suggestions are a bonus when New York City already answered "no match"
        }
    }

    /// <summary>Open HPD violations for search cards. Null for New Jersey, so a similar NYC address is never shown instead.</summary>
    public static async Task<OpenViolationCounts?> GetOpenViolationsAsync(string address)
    {
        if (AddressRegion.IsNewJersey(address) || await FindNewJerseyAsync(address) is not null)
            return null;
        return await NycPublicRecords.GetOpenViolationsAsync(address);
    }

    private static async Task<NjBuilding?> FindNewJerseyAsync(string address)
    {
        if (AddressRegion.IsNewJersey(address))
            return await NjPublicRecords.FindBuildingAsync(address);
        if (!AddressRegion.MayNameNewJerseyTown(address))
            return null;
        try
        {
            return await NjPublicRecords.FindBuildingAsync(address);
        }
        catch (Exception ex) when (IsNetworkError(ex))
        {
            return null; // not known to be in New Jersey; New York City's records can still answer
        }
    }

    private static bool IsNetworkError(Exception ex) => ex is HttpRequestException or JsonException or TaskCanceledException;
}
