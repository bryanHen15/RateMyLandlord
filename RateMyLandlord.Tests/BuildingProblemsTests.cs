using RateMyLandlord.Maui;

namespace RateMyLandlord.Tests;

public class BuildingProblemsTests
{
    private static readonly DateTime Today = new(2027, 1, 2);

    private static PublicRecordReport Report(ViolationSummary violations, TenantRedFlags? flags, int buildings = 1) => new(
        new BuildingMatch("10 Main St", "10 Main St, Bronx", "Bronx", "2000000001", "2000001"),
        RecordScope.Lot, buildings, violations, [], 0, null, flags);

    private static TenantRedFlags Flags(RodentSummary? rodents = null, VacateSummary? vacates = null) =>
        new(0, null, 0, 0, false, 0, null, null, rodents ?? new(0, 0, null), vacates ?? new(0, false, null, null, 0),
            Buildings: new(0, 0, null));

    [Fact]
    public void A_quiet_building_has_no_problem_list() =>
        Assert.Empty(Report(new(2, 0, 0, 2, []), Flags(new(4, 0, null))).Problems());

    private static TenantRedFlags EverythingWrong() =>
        Flags(new(3, 2, Today), new(1, true, "Fire Damage", Today, 0)) with
        {
            HarassmentFinding = true, HarassmentCaseOpened = new(2019, 3, 1), OpenLitigations = 2,
            Evictions3Years = 4, BedbugInfestedUnits = 1, BedbugFiledOn = new(2026, 12, 1),
            Buildings = new(5, 2, Today)
        };

    [Fact]
    public void Serious_records_are_listed_worst_first_with_their_years() =>
        Assert.Equal(
            ["An HPD vacate order with no lift date, from 2027", "1 immediately hazardous violation open",
             "3 hazardous violations open", "2 Class 1 (immediately hazardous) Buildings Department summonses not marked resolved",
             "A tenant harassment finding, case opened 2019", "2 open housing court cases",
             "4 evictions in 3 years", "Bedbugs reported in the owner's 2026 filing",
             "Rats found by city inspectors in the last 3 years"],
            Report(new(0, 3, 1, 4, []), EverythingWrong()).Problems(Today));

    [Fact]
    public void Lot_wide_records_say_so_when_the_lot_has_several_buildings()
    {
        var lot = Report(new(0, 1, 0, 1, []), EverythingWrong(), buildings: 3);
        Assert.All(lot.Problems(Today), p => Assert.EndsWith("(on this tax lot)", p));

        // "Just this building" counts violations for the building alone.
        var one = (lot with { Scope = RecordScope.Building }).Problems(Today);
        Assert.Equal("1 hazardous violation open", one.Single(p => !p.EndsWith("(on this tax lot)")));
    }

    [Fact]
    public void An_old_bedbug_filing_is_not_a_current_problem() =>
        Assert.Empty(Report(new(0, 0, 0, 0, []),
            Flags() with { BedbugInfestedUnits = 2, BedbugFiledOn = new(2019, 12, 1) }).Problems(Today));

    [Fact]
    public void A_report_missing_any_source_is_incomplete()
    {
        var report = Report(new(0, 0, 0, 0, []), Flags());
        Assert.False(report.Incomplete);
        Assert.True((report with { ViolationsLoaded = false }).Incomplete);
        Assert.True((report with { DetailsLoaded = false }).Incomplete);
        Assert.True((report with { DetailsLoaded = false }).RedFlagsMayBeAnotherBuilding);
        Assert.DoesNotContain("0 immediately", ShareText.ForBuilding(
            new LandlordProperty("Acme", "10 Main St"), report with { ViolationsLoaded = false }));
    }

    [Fact]
    public void Share_text_dates_old_findings_and_drops_old_bedbug_filings()
    {
        var flags = Flags() with
        {
            HarassmentFinding = true, HarassmentCaseOpened = new(2019, 3, 1), BedbugInfestedUnits = 2,
            BedbugFiledOn = new(2019, 12, 1)
        };
        var text = ShareText.ForBuilding(new LandlordProperty("Acme", "10 Main St"), Report(new(0, 1, 0, 1, []), flags, buildings: 2));
        Assert.Contains("hazardous HPD violations open on this tax lot", text);
        Assert.Contains("tenant harassment finding (case opened 2019)", text);
        Assert.DoesNotContain("bedbugs", text);
    }

    [Theory]
    [InlineData(503, true)]
    [InlineData(429, true)]
    [InlineData(404, false)]
    [InlineData(200, false)]
    public void Only_busy_answers_are_tried_again(int status, bool again) =>
        Assert.Equal(again, NycPublicRecords.IsBusy((System.Net.HttpStatusCode)status));

    [Fact]
    public void The_latest_harassment_case_is_dated() =>
        Assert.Equal(new DateTime(2021, 5, 1), NycPublicRecords.LatestHarassmentCase(
        [
            new("CLOSED", "After Trial", new(2015, 1, 1)),
            new("CLOSED", "After Inquest", new(2021, 5, 1)),
            new("PENDING", "No Harassment", new(2026, 1, 1))
        ]));

    [Fact]
    public void Open_violations_are_listed_even_without_the_other_records() =>
        Assert.Equal(["2 immediately hazardous violations open"], Report(new(0, 0, 2, 2, []), null).Problems());

    [Fact]
    public void A_whole_building_order_supplies_the_reason_and_date()
    {
        var summary = NycPublicRecords.SummarizeVacates(
        [
            new("Partial", "Illegal Occupancy", new(2026, 6, 1), null),
            new("Entire Building", "Fire Damage", new(2025, 3, 10), null),
            new("Partial", "Habitability", new(2024, 1, 5), new(2024, 6, 1)),
            new("Partial", "Fire Damage", new(2015, 1, 5), new(2015, 6, 1))
        ], Today);
        Assert.Equal(new VacateSummary(2, true, "Fire Damage", new DateTime(2025, 3, 10), 1), summary);
    }

    [Theory]
    [InlineData(2040, 8, 20, null)]
    [InlineData(2027, 1, 4, "2027-01-04")]
    public void Only_clearly_wrong_future_dates_are_left_out(int year, int month, int day, string? shown)
    {
        var summary = NycPublicRecords.SummarizeVacates([new("Partial", "Illegal Occupancy", new(year, month, day), null)], Today);
        Assert.Equal(shown, summary.Dated?.ToString("yyyy-MM-dd"));
        Assert.Equal(1, summary.NotLifted);
    }

    [Fact]
    public void Buildings_violations_are_counted_by_class()
    {
        var summary = NycPublicRecords.SummarizeBuildings(
            [("CLASS - 1", 2, "20250301", "2008222"), ("CLASS - 2", 3, "20261105", "2008223"), ("Hazardous", 1, null, "2000000")]);
        Assert.Equal(new BuildingsSummary(6, 2, new DateTime(2026, 11, 5), 2), summary);
        Assert.Equal(new BuildingsSummary(0, 0, null), NycPublicRecords.SummarizeBuildings([]));
    }

    [Fact]
    public void Complaint_kinds_written_two_ways_are_counted_once()
    {
        var merged = NycPublicRecords.MergeComplaints(
            [("PLUMBING", 5), ("HEAT/HOT WATER", 4), ("Heat/Hot Water", 3), (null, 1)]);
        Assert.Equal([new("Heat/hot water", 7), new("Plumbing", 5), new ComplaintCount("Other", 1)], merged);
    }

    [Fact]
    public void Only_rat_activity_counts_as_rats()
    {
        var summary = NycPublicRecords.SummarizeRodents(
        [
            ("Passed", 5, new(2026, 12, 1)),
            ("Failed for Other Reason", 2, new(2026, 11, 1)),
            ("Failed for Rat Activity", 1, new(2025, 4, 1)),
            ("Failed for Rat Activity and Other Reason", 2, new(2026, 2, 1))
        ]);
        Assert.Equal(new RodentSummary(10, 3, new DateTime(2026, 2, 1)), summary);
        Assert.Equal(new RodentSummary(0, 0, null), NycPublicRecords.SummarizeRodents([]));
    }

    [Fact]
    public void A_source_that_did_not_answer_marks_the_records_incomplete()
    {
        Assert.False(Flags().Incomplete);
        Assert.True((Flags() with { Rodents = null }).Incomplete);
        Assert.True((Flags() with { EvictionsLoaded = false }).Incomplete);
        Assert.True((Flags() with { EvictionsLoaded = false }).AnyLoaded);
        Assert.False((Flags() with
        {
            Rodents = null, Vacates = null, Buildings = null, EvictionsLoaded = false, LitigationLoaded = false, BedbugsLoaded = false
        }).AnyLoaded);
    }

    [Fact]
    public void Missing_complaints_are_left_out_of_the_share_text()
    {
        var report = Report(new(0, 1, 0, 1, []), Flags()) with { ComplaintsLoaded = false };
        Assert.True(report.Incomplete);
        var text = ShareText.ForBuilding(new LandlordProperty("Acme", "10 Main St"), report);
        Assert.Contains("1 hazardous HPD violations open.", text);
        Assert.DoesNotContain("311", text);
    }

    [Fact]
    public async Task Incomplete_results_are_asked_for_again()
    {
        var cache = new Dictionary<string, Task<int>>();
        var loads = 0;
        Task<int> Load() => Task.FromResult(++loads);

        Assert.Equal(1, await NycPublicRecords.CachedAsync(cache, "a", Load, n => n > 1));
        Assert.Equal(2, await NycPublicRecords.CachedAsync(cache, "a", Load, n => n > 1));
        Assert.Equal(2, await NycPublicRecords.CachedAsync(cache, "a", Load, n => n > 1));
    }
}
