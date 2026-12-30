using System.Text.RegularExpressions;

namespace RateMyLandlord.Maui;

/// <summary>
/// The rules a person accepts before posting, and the filter that refuses text breaking the clearest of them.
/// The shared database has the same filter (content_problem in supabase/schema.sql), which is the one that
/// can't be bypassed. Both are tested against supabase/tests/content_cases.tsv; change them together.
/// </summary>
public static partial class ReviewRules
{
    /// <summary>Raise this (and rules_version() in schema.sql) when the rules change: people accept them again.</summary>
    public const int Version = 1;

    public const string Summary =
        "• Review only places you've rented, and describe what happened to you.\n" +
        "• No names, phone numbers, emails, apartment numbers or other personal details.\n" +
        "• No threats, slurs or harassment, and no links or ads.\n" +
        "• One review per building. Never review your own.\n\n" +
        "Reviews that break these rules are refused or removed.";

    /// <summary>What is wrong with the text ("phone number", "threat"...), or null if it is fine.</summary>
    public static string? Problem(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (Email().IsMatch(text)) return "email address";
        if (LongPhone().IsMatch(text) || ShortPhone().IsMatch(text)) return "phone number";
        if (Link().IsMatch(text)) return "link";
        if (ShortUnit().IsMatch(text) || Apartment().IsMatch(text) || HashUnit().IsMatch(text)) return "apartment number";
        if (Threat().IsMatch(text) || SelfHarm().IsMatch(text) || DeathWish().IsMatch(text)) return "threat";
        return null;
    }

    /// <summary>The same check for a building's address and company name. "998-1000 Broadway" is a range of
    /// house numbers, not a phone number. The database does this too (check_property_content).</summary>
    public static string? BuildingProblem(string address, string landlord)
    {
        var span = Regex.Match(address, @"^\s*([0-9]{1,4})-([0-9]{1,4})(?=\s+[^0-9\s])");
        if (span.Success && int.Parse(span.Groups[2].Value) - int.Parse(span.Groups[1].Value) is >= 0 and <= 200)
            address = "1" + address[span.Length..];
        return Problem($"{address}\n{landlord}");
    }

    public static string Message(string problem) =>
        $"Please take out the {problem}. Reviews can't include personal details, links or threats.";

    [GeneratedRegex(@"[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}", RegexOptions.IgnoreCase)]
    private static partial Regex Email();

    [GeneratedRegex(@"(^|[^0-9])(\+?1[ .-]?)?(\([0-9]{3}\)|[0-9]{3})[ .-]?[0-9]{3}[ .-]?[0-9]{4}($|[^0-9])")]
    private static partial Regex LongPhone();

    [GeneratedRegex(@"(^|[^0-9-])[0-9]{3}-[0-9]{4}($|[^0-9-])")]
    private static partial Regex ShortPhone();

    [GeneratedRegex(@"(https?://|www\.)", RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    [GeneratedRegex(@"\b(apt|unit)\.?\s*#?\s*[0-9]{1,4}[a-z]?\b(?!\s*(hours?|days?|weeks?|months?|years?|times?))", RegexOptions.IgnoreCase)]
    private static partial Regex ShortUnit();

    [GeneratedRegex(@"\bapartment\s*(#\s*[0-9]{1,4}[a-z]?|[0-9]{1,4}[a-z])\b", RegexOptions.IgnoreCase)]
    private static partial Regex Apartment();

    [GeneratedRegex(@"#\s?[0-9]{1,3}[a-z]\b", RegexOptions.IgnoreCase)]
    private static partial Regex HashUnit();

    [GeneratedRegex(@"\b(i['’]?ll|i will|i['’]?m going to|i am going to|i['’]?m gonna|we['’]?ll|we will)\s+(kill|shoot|stab|hurt|attack|beat up|burn|blow up)\s+(you|him|her|them|the (landlord|super|manager|owner|building|office))\b", RegexOptions.IgnoreCase)]
    private static partial Regex Threat();

    [GeneratedRegex(@"\bkill yourself\b", RegexOptions.IgnoreCase)]
    private static partial Regex SelfHarm();

    [GeneratedRegex(@"\b(deserves?|should)\s+(to\s+)?(die|be shot)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DeathWish();
}
