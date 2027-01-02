using System.Text.Json;
using RateMyLandlord.Maui;

namespace RateMyLandlord.Tests;

public class PublicRecordsTests
{
    [Theory]
    [InlineData("§ 27-2005 ADM CODE: REPAIR THE BROKEN OR DEFECTIVE PLASTERED SURFACES", "Repair the broken or defective plastered surfaces")]
    [InlineData("  ABATE   THE NUISANCE  ", "Abate the nuisance")]
    public void Cleans_hpd_violation_text(string raw, string expected) =>
        Assert.Equal(expected, NycPublicRecords.CleanViolationText(raw));

    [Theory]
    [InlineData("M.H.R. Mgmt, Inc.", "MHR MGMT INC")]
    [InlineData("  Smith  &  Sons ", "SMITH & SONS")]
    public void Normalizes_landlord_names(string raw, string expected) =>
        Assert.Equal(expected, LandlordRecords.NormalizeName(raw));

    [Fact]
    public void Litigation_summary_counts_open_recent_and_harassment()
    {
        var today = new DateTime(2026, 12, 1);
        var rows = new[]
        {
            new LitigationRow("PENDING", "No Harassment", new DateTime(2026, 5, 1)),
            new LitigationRow("CLOSED", "After Trial", new DateTime(2019, 1, 1)),
            new LitigationRow("Closed", null, new DateTime(2025, 2, 1)),
            new LitigationRow("pending", "", null),
        };
        var (open, recent, harassment) = NycPublicRecords.SummarizeLitigations(rows, today);
        Assert.Equal(2, open);
        Assert.Equal(2, recent);
        Assert.True(harassment);
    }

    [Fact]
    public void Only_the_citys_pending_status_counts_as_an_open_case()
    {
        var rows = new[]
        {
            new LitigationRow("PENDING", null, null),
            new LitigationRow("APPLICATION PENDING", null, null),
            new LitigationRow("CLOSED", null, null),
        };
        Assert.Equal(1, NycPublicRecords.SummarizeLitigations(rows, new DateTime(2026, 1, 1)).Open);
    }

    [Fact]
    public void No_harassment_rows_are_not_a_finding()
    {
        var rows = new[] { new LitigationRow("CLOSED", "No Harassment", new DateTime(2024, 1, 1)) };
        Assert.False(NycPublicRecords.SummarizeLitigations(rows, new DateTime(2026, 1, 1)).Harassment);
    }

    [Fact]
    public void Bedbug_filings_add_up_each_buildings_latest()
    {
        var rows = new (string?, DateTime?, int, int)[]
        {
            ("a", new DateTime(2026, 3, 1), 2, 60),
            ("a", new DateTime(2026, 3, 1), 2, 60),    // the same filing twice
            ("a", new DateTime(2025, 3, 1), 9, 60),    // last year's
            ("b", new DateTime(2026, 12, 20), 0, 40),  // filed on another day
            ("c", new DateTime(2019, 1, 1), 7, 10),    // stopped filing long ago
            ("d", null, 50, 50),
        };
        var (infested, units, filed) = NycPublicRecords.LatestBedbugFiling(rows);
        Assert.Equal(2, infested);
        Assert.Equal(100, units);
        Assert.Equal(new DateTime(2026, 3, 1), filed);
    }

    [Fact]
    public void Bedbugs_with_no_filings_is_empty()
    {
        var (infested, units, filed) = NycPublicRecords.LatestBedbugFiling([]);
        Assert.Equal(0, infested);
        Assert.Null(units);
        Assert.Null(filed);
    }

    [Theory]
    [InlineData("2009171", "2028800017", "bin='2009171'")]
    [InlineData("3000000", "3073030045", "boroid='3' AND block='7303' AND lot='45'")]
    public void A_placeholder_building_number_is_never_looked_up(string bin, string bbl, string filter) =>
        Assert.Equal(filter, NycPublicRecords.RegistrationFilter(bin, bbl));

    [Theory]
    [InlineData(null, "Example Management")]
    [InlineData("2026-09-01", "Example Management")]    // probably just late renewing
    [InlineData("2024-09-01", "Landlord not listed")]
    public void A_long_lapsed_registration_names_no_landlord(string? ranOut, string expected)
    {
        var registration = new BuildingRegistration(null, "Example Management",
            RanOut: ranOut is null ? null : DateTime.Parse(ranOut, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(expected, NycPublicRecords.LandlordFor(Found("2009171", registration), new DateTime(2027, 1, 1)));
    }

    [Theory]
    [InlineData("2009171", "Landlord not registered")]
    [InlineData("2000000", "Landlord not listed")]      // we couldn't ask about this building by itself
    public void Not_registered_is_only_said_of_a_building_that_was_looked_up(string bin, string expected) =>
        Assert.Equal(expected, NycPublicRecords.LandlordFor(Found(bin, null), new DateTime(2027, 1, 1)));

    private static PublicRecordReport Found(string bin, BuildingRegistration? registration) => new(
        new BuildingMatch("1 Example St", "1 Example St, Bronx", "Bronx", "2000010001", bin), RecordScope.Lot, 1,
        new ViolationSummary(0, 0, 0, 0, []), [], 0, registration);

    [Theory]
    [InlineData("N/A", true)]
    [InlineData("n.a.", true)]
    [InlineData("Self-Managed", true)]
    [InlineData("-", true)]
    [InlineData("12", true)]
    [InlineData("NA REALTY LLC", false)]
    [InlineData("1520 SEDGWICK LLC", false)]
    public void Filler_in_a_company_box_is_not_a_company(string name, bool filler) =>
        Assert.Equal(filler, NycPublicRecords.IsFillerName(name));

    [Fact]
    public void A_filler_agent_gives_way_to_the_owner()
    {
        var reg = NycPublicRecords.SummarizeContacts(Contacts("""
            [{"type":"Agent","corporationname":"N/A"},{"type":"CorporateOwner","corporationname":"EXAMPLE HOLDINGS LLC"}]
            """))!;
        Assert.Null(reg.ManagingAgent);
        Assert.NotNull(reg.Owner);
        Assert.False(reg.HasIndividual);
    }

    [Theory]
    [InlineData(", § 12-01, § 12-03 RCNY REPAIR THE EXAMPLE", "Repair the example")]
    [InlineData("§ 300 M/D LAW FILE PLANS FOR THE EXAMPLE", "File plans for the example")]
    [InlineData("§ 329, M/D LAW AND DEPT. RULES AND REGS. PROVIDE THE EXAMPLE", "Provide the example")]
    [InlineData("§ 9, 170, 171 M.D.LAW-FILE PLANS", "File plans")]
    [InlineData("§27-2033.3(B) CORRECT THE EXAMPLE", "Correct the example")]
    [InlineData("§ 213, SUBD. 5 M/D LAW DISCONTINUE USE", "Discontinue use")]
    [InlineData("§ 27-2005 ADMIN. CODE: REPAIR THE EXAMPLE", "Repair the example")]
    [InlineData("SECTION 27-2005 ADM CODE REPAIR THE EXAMPLE", "Repair the example")]
    [InlineData("§ 300 M/D LAW & 309 M/D LAW FILE PLANS", "File plans")]
    [InlineData("SECTIONAL LADDER IS BROKEN", "Sectional ladder is broken")]
    [InlineData("(B) 27-2142(A) HMC: THE EXAMPLE", "The example")]
    [InlineData("(A) § HMC:FILE THE EXAMPLE", "File the example")]
    [InlineData("(2) WINDOW GUARDS MISSING", "(2) window guards missing")]
    [InlineData("( C) MDL AND 28 RCNY REPAIR THE EXAMPLE", "Repair the example")]
    [InlineData("567 (C) § 27-2005 HMC: THE EXAMPLE", "The example")]
    [InlineData("§ 27-2045(B)(1)(A) HMC, § 12-01, § 12-03 RCNY REPAIR, REPLACE THE EXAMPLE", "Repair, replace the example")]
    public void Violation_text_loses_a_leading_comma_and_section_numbers(string raw, string shown) =>
        Assert.Equal(shown, NycPublicRecords.CleanViolationText(raw));

    [Theory]
    [InlineData("MAXWELL-KATES INC.", "Maxwell Kates", true)]
    [InlineData("MAXWELL KATES INC", "Maxwell - Kates", true)]
    [InlineData("R.E.M. RESIDENTIAL", "REM RESIDENTIAL", true)]
    [InlineData("ACME INC", "ACME", false)]                          // too short to drop the "Inc"
    [InlineData("EXAMPLE HOLDINGS LLC", "EXAMPLE HOLDINGS CORP", false)]
    public void One_company_written_two_ways_is_recognised(string first, string second, bool same) =>
        Assert.Equal(same, LandlordRecords.SameCompany(first, second));

    private static List<JsonElement> Contacts(string json) => [.. JsonDocument.Parse(json).RootElement.EnumerateArray()];

    [Fact]
    public void Registration_never_carries_a_private_persons_name()
    {
        var reg = NycPublicRecords.SummarizeContacts(Contacts("""
            [{"type":"IndividualOwner","firstname":"JANE","lastname":"EXAMPLE"},
             {"type":"JointOwner","corporationname":"JOHN EXAMPLE"},
             {"type":"Agent","firstname":"SAM","lastname":"SAMPLE"}]
            """))!;
        Assert.Null(reg.Owner);
        Assert.Null(reg.ManagingAgent);
        Assert.Equal(BuildingRegistration.PrivateIndividual, reg.DisplayLandlord);
        Assert.True(reg.HasIndividual);
        Assert.DoesNotContain("example", reg.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Registration_keeps_company_names()
    {
        var reg = NycPublicRecords.SummarizeContacts(Contacts("""
            [{"type":"CorporateOwner","corporationname":"MAPLE HOLDINGS LLC","firstname":"JANE","lastname":"EXAMPLE"},
             {"type":"Agent","corporationname":"ACME MGMT"}]
            """))!;
        Assert.Contains("maple", reg.Owner!, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(reg.ManagingAgent);
        Assert.False(reg.HasIndividual);
    }

    [Fact]
    public void No_contacts_means_no_registration() => Assert.Null(NycPublicRecords.SummarizeContacts([]));
}
