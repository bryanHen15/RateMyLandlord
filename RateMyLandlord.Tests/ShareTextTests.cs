using RateMyLandlord.Maui;

namespace RateMyLandlord.Tests;

public class ShareTextTests
{
    [Fact]
    public void Includes_rating_and_red_flags()
    {
        var property = new LandlordProperty("Acme Mgmt", "10 Main St, Bronx")
        {
            Reviews = [new TenantReview(4, 4, 4, 4, "", "", "Current tenant", WouldRentAgain: true)]
        };
        var report = new PublicRecordReport(
            new BuildingMatch("10 Main St", "10 Main St, Bronx", "Bronx", "2000000001", "2000001"),
            RecordScope.Lot, 1, new ViolationSummary(0, 2, 1, 5, []), [], 7, null,
            new TenantRedFlags(2, new DateTime(2026, 6, 1), 1, 1, true, 0, null, null));

        var text = ShareText.ForBuilding(property, report);

        Assert.Contains("10 Main St, Bronx", text);
        Assert.Contains("★ 4.0/5 from 1 renter review", text);
        Assert.Contains("100% would rent again", text);
        Assert.Contains("1 immediately hazardous and 2 hazardous", text);
        Assert.Contains("tenant harassment finding", text);
        Assert.Contains("2 evictions in 3 years", text);
        Assert.DoesNotContain("bedbugs", text);
    }

    [Fact]
    public void Works_without_reviews_or_records()
    {
        var text = ShareText.ForBuilding(new LandlordProperty("Acme", "1 Main St"), null);
        Assert.Contains("No tenant reviews yet.", text);
    }
}
