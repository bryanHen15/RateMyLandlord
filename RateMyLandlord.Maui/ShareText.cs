using System.Globalization;
using System.Text;

namespace RateMyLandlord.Maui;

/// <summary>Plain-text snapshot of a building, for the share sheet (texts, group chats, email).</summary>
public static class ShareText
{
    public static string ForBuilding(LandlordProperty property, PublicRecordReport? report, NjPropertyReport? njReport = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"🏠 {property.PropertyAddress}");
        if (!PropertyStore.IsPlaceholderLandlord(property.LandlordOrManager))
            sb.AppendLine($"Managed by {property.LandlordOrManager}");

        var summary = property.GetSummary();
        if (summary.ReviewCount == 0)
        {
            sb.AppendLine("No tenant reviews yet.");
        }
        else if (!summary.HasScore)
        {
            sb.AppendLine($"{Plural(summary.ReviewCount, "renter review")} so far, not enough for a score.");
        }
        else
        {
            sb.Append(CultureInfo.InvariantCulture, $"★ {summary.OverallAverage:0.0}/5 from {Plural(summary.ReviewCount, "renter review")}");
            if (summary.WouldRentAgainShare is { } share)
                sb.Append(CultureInfo.InvariantCulture, $" · {share * 100:0}% would rent again");
            sb.AppendLine();
        }

        if (report is not null)
        {
            var v = report.Violations;
            var complaints = report.ComplaintsLoaded
                ? $", {Plural(report.Total311, "311 housing complaint")} in the last 12 months"
                : "";
            var wholeLot = report.Scope == RecordScope.Lot && report.RedFlagsMayBeAnotherBuilding ? " on this tax lot" : "";
            var violations = report.ViolationsLoaded
                ? $"{v.OpenC} immediately hazardous and {v.OpenB} hazardous HPD violations open{wholeLot}"
                : "HPD violations didn't load";
            sb.AppendLine($"NYC records: {violations}{complaints}.");
            if (report.RedFlags is { } f)
            {
                var flags = new List<string>();
                if (f.Vacates is { NotLifted: > 0 }) flags.Add("HPD vacate order with no lift date");
                if (f.Buildings is { MostSerious: > 0 } dob)
                    flags.Add($"{dob.MostSerious} Class 1 Buildings Department summons{(dob.MostSerious == 1 ? "" : "es")} not marked resolved");
                if (f.HarassmentFinding)
                    flags.Add("tenant harassment finding" +
                              (f.HarassmentCaseOpened is { } opened ? $" (case opened {opened.Year})" : ""));
                if (f.OpenLitigations > 0) flags.Add(Plural(f.OpenLitigations, "open housing court case"));
                if (f.HasEvictions) flags.Add($"{Plural(f.Evictions3Years, "eviction")} in 3 years");
                if (f.HasBedbugs && f.BedbugFiledOn is { } filed && filed >= DateTime.Today.AddYears(-2))
                    flags.Add($"bedbugs reported in the {filed.Year} filing");
                if (f.Rodents is { RatFindings: > 0 }) flags.Add("rats found by city inspectors");
                if (flags.Count > 0)
                    sb.AppendLine("⚠️ " + (report.RedFlagsMayBeAnotherBuilding ? "On this tax lot: " : "") +
                                  string.Join(", ", flags) + ".");
            }
        }

        if (njReport?.Facts is { HasDetails: true } facts)
        {
            var parts = new List<string>();
            if (facts.PropertyType is { } type) parts.Add(type);
            if (facts.YearBuilt is { } year) parts.Add($"built {year}");
            if (facts.Homes is { } homes) parts.Add(Plural(homes, "home"));
            sb.AppendLine($"New Jersey records: {string.Join(", ", parts)}.");
        }

        sb.Append("Checked on Building Rater.");
        return sb.ToString();
    }

    private static string Plural(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";
}
