namespace RateMyLandlord.Maui;

/// <summary>One thing worth knowing before signing a lease, with the official page it comes from.</summary>
public record HelpItem(string Icon, string Text, string LinkLabel, string Url);

/// <summary>
/// Official tenant information for New Jersey and New York City. General information, not legal advice.
/// Checked in January 2027 against the linked pages; check again before a release. The flood line's exemption for
/// small buildings comes from the law itself, P.L.2023 c.93 (https://pub.njleg.gov/Bills/2022/PL23/93_.HTM), not
/// from the linked notice.
/// </summary>
public static class TenantHelp
{
    public const string Disclaimer = "General information from official pages, checked January 2027. Not legal advice.";

    /// <param name="yearBuilt">From the state's parcel records; null when unknown, which keeps the lead paint line.</param>
    public static IReadOnlyList<HelpItem> NewJersey(int? yearBuilt)
    {
        var items = new List<HelpItem>
        {
            new("🌊", "Flood risk: before you sign, most landlords must tell you in writing whether the building is in a " +
                      "flood zone and whether it has flooded. Some small buildings are exempt.",
                "State flood notice", "https://nj.gov/dca/codes/offices/pdf/Flood_Risk_Notice.pdf")
        };
        if (yearBuilt is not >= 1978)
            items.Add(new("🎨", "Lead paint: many rentals built before 1978 have to be inspected and hold a lead-safe " +
                                "certificate. Some are exempt, including some apartment buildings with no open lead " +
                                "violations. Ask for the certificate or the reason there isn't one.",
                "State lead paint rules", "https://www.nj.gov/dca/codes/resources/leadpaint.shtml"));
        items.Add(new("📘", "Your rights: Truth in Renting is the state's guide for tenants and landlords.",
            "Read Truth in Renting", "https://www.nj.gov/dca/codes/publications/pdf_lti/t_i_r.pdf"));
        return items;
    }

    private const string NycRights =
        "https://www.nyc.gov/site/hpd/services-and-information/tenants-rights-and-responsibilities.page";

    public static IReadOnlyList<HelpItem> NewYorkCity() =>
    [
        new("🐛", "Bedbugs: the owner must tell a new tenant about the past year's bedbug history.",
            "City bedbug rules", "https://www.nyc.gov/site/hpd/services-and-information/bedbugs.page"),
        new("🔥", "Heat: from October 1 to May 31, at least 68°F from 6am to 10pm when it's below 55°F outside, and at " +
                  "least 62°F overnight. Hot water all year.",
            "City tenant rights", NycRights),
        new("📞", "A problem now? Report it to 311, or ask 311 for the Tenant Helpline.",
            "How to report it", NycRights)
    ];
}
