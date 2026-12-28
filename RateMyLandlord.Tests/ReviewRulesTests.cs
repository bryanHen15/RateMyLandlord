using RateMyLandlord.Maui;

namespace RateMyLandlord.Tests;

public class ReviewRulesTests
{
    /// <summary>The same file the database filter is tested against, so the two can't drift apart.</summary>
    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var line in File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "content_cases.tsv")))
            if (line.Split('\t') is [var expected, var body])
                data.Add(expected, body);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Filter_matches_the_shared_cases(string expected, string body) =>
        Assert.Equal(expected, ReviewRules.Problem(body) ?? "ok");

    [Fact]
    public void Empty_text_is_fine()
    {
        Assert.Null(ReviewRules.Problem(null));
        Assert.Null(ReviewRules.Problem(""));
    }

    [Fact]
    public void Deleting_my_data_keeps_other_peoples_reviews()
    {
        var mine = new TenantReview(1, 1, 1, 1, "mine", "", Id: "a");
        var theirs = new TenantReview(5, 5, 5, 5, "theirs", "", Id: "b", IsMine: false, Synced: true);
        var list = new List<LandlordProperty>
        {
            new("X LLC", "1 A St") { Reviews = [mine] },
            new("Y LLC", "2 B St") { Reviews = [mine, theirs] }
        };

        PropertyStore.RemoveMine(list);

        var left = Assert.Single(list);
        Assert.Equal("2 B St", left.PropertyAddress);
        Assert.Equal(theirs, Assert.Single(left.Reviews));
    }
}
