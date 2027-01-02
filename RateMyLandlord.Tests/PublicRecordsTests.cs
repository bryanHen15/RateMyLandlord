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
    public void Bedbugs_add_up_buildings_from_the_latest_filing_only()
    {
        var rows = new (DateTime?, int, int)[]
        {
            (new DateTime(2026, 3, 1, 10, 0, 0), 2, 40),
            (new DateTime(2026, 3, 1, 15, 0, 0), 1, 60),
            (new DateTime(2025, 3, 1), 9, 100),
            (null, 50, 50),
        };
        var (infested, units, filed) = NycPublicRecords.LatestBedbugFiling(rows);
        Assert.Equal(3, infested);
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
