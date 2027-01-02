using RateMyLandlord.Maui;

namespace RateMyLandlord.Tests;

public class BuildingProblemsTests
{
    private static readonly DateTime Today = new(2027, 1, 2);

    private static PublicRecordReport Report(ViolationSummary violations, TenantRedFlags? flags) => new(
        new BuildingMatch("10 Main St", "10 Main St, Bronx", "Bronx", "2000000001", "2000001"),
        RecordScope.Lot, 1, violations, [], 0, null, flags);

    private static TenantRedFlags Flags(RodentSummary? rodents = null, VacateSummary? vacates = null) =>
        new(0, null, 0, 0, false, 0, null, null, rodents ?? new(0, 0, null), vacates ?? new(0, false, null, null, 0));

    [Fact]
    public void A_quiet_building_has_no_problem_list() =>
        Assert.Empty(Report(new(2, 0, 0, 2, []), Flags(new(4, 0, null))).Problems());

    [Fact]
    public void Serious_records_are_listed_worst_first()
    {
        var flags = Flags(new(3, 2, Today), new(1, true, "Fire Damage", Today, 0)) with
        {
            HarassmentFinding = true, OpenLitigations = 2, Evictions3Years = 4, BedbugInfestedUnits = 1
        };
        Assert.Equal(
            ["A city vacate order is in effect", "1 immediately hazardous violation open", "3 hazardous violations open",
             "A tenant harassment finding", "2 open housing court cases", "4 evictions in 3 years",
             "Bedbugs reported by the owner", "Rats found by city inspectors"],
            Report(new(0, 3, 1, 4, []), flags).Problems());
    }

    [Fact]
    public void Open_violations_are_listed_even_without_the_other_records() =>
        Assert.Equal(["2 immediately hazardous violations open"], Report(new(0, 0, 2, 2, []), null).Problems());

    [Fact]
    public void A_vacate_order_without_a_lift_date_is_in_effect()
    {
        var summary = NycPublicRecords.SummarizeVacates(
        [
            new("Partial", "Illegal Occupancy", new(2019, 5, 1), null),
            new("Entire Building", "Fire Damage", new(2025, 3, 10), null),
            new("Partial", "Habitability", new(2024, 1, 5), new(2024, 6, 1)),
            new("Partial", "Fire Damage", new(2015, 1, 5), new(2015, 6, 1))
        ], Today);
        Assert.Equal(new VacateSummary(2, true, "Fire Damage", new DateTime(2025, 3, 10), 1), summary);
    }

    [Fact]
    public void An_impossible_start_date_is_left_out()
    {
        var summary = NycPublicRecords.SummarizeVacates([new("Partial", "Illegal Occupancy", new(2040, 8, 20), null)], Today);
        Assert.Equal(new VacateSummary(1, false, "Illegal Occupancy", null, 0), summary);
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
