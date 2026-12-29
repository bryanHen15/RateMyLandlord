using System.Text.Json;
using RateMyLandlord.Maui;

namespace RateMyLandlord.Tests;

public class ScoringTests
{
    private static TenantReview Review(int score, bool? rentAgain = null, VerificationStatus verification = VerificationStatus.None,
        params string[] tags) =>
        new(score, score, score, score, "", "", "Former tenant", new DateTime(2026, 1, 1), verification, null, tags, rentAgain);

    [Fact]
    public void Empty_property_has_no_score()
    {
        var summary = new LandlordProperty("Acme", "1 Main St").GetSummary();
        Assert.Equal(0, summary.ReviewCount);
        Assert.Equal(0, summary.OverallAverage);
        Assert.Null(summary.WouldRentAgainShare);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void No_score_until_three_reviews(int count)
    {
        var property = new LandlordProperty("Acme", "1 Main St")
        {
            Reviews = [.. Enumerable.Range(0, count).Select(_ => Review(1, rentAgain: false, tags: ["Pests"]))]
        };
        var summary = property.GetSummary();

        Assert.False(summary.HasScore);
        Assert.Equal(count, summary.ReviewCount);
        Assert.Equal(0, summary.OverallAverage);
        Assert.Equal(0, summary.MaintenanceAvg);
        Assert.Equal(0, summary.CommunicationAvg);
        Assert.Equal(0, summary.HabitabilityAvg);
        Assert.Equal(0, summary.LeaseFairnessAvg);
        Assert.Null(summary.WouldRentAgainShare);
        Assert.Equal(("Pests", count), summary.TopTags![0]);
    }

    [Fact]
    public void Verified_weight_does_not_count_as_an_extra_review()
    {
        var property = new LandlordProperty("Acme", "1 Main St")
        {
            Reviews = [Review(5, verification: VerificationStatus.Verified), Review(2)]
        };
        Assert.False(property.GetSummary().HasScore);
    }

    [Fact]
    public void Third_review_gives_a_score()
    {
        var property = new LandlordProperty("Acme", "1 Main St") { Reviews = [Review(2), Review(3), Review(4)] };
        var summary = property.GetSummary();
        Assert.True(summary.HasScore);
        Assert.Equal(3.0, summary.OverallAverage, 3);
    }

    [Fact]
    public void Verified_reviews_count_double()
    {
        var property = new LandlordProperty("Acme", "1 Main St")
        {
            Reviews = [Review(5, verification: VerificationStatus.Verified), Review(2), Review(1)]
        };
        // (5*2 + 2*1 + 1*1) / 4 = 3.25
        Assert.Equal(3.25, property.GetSummary().OverallAverage, 3);
        Assert.Equal(1, property.GetSummary().VerifiedCount);
    }

    [Fact]
    public void Pending_and_rejected_reviews_count_once()
    {
        var property = new LandlordProperty("Acme", "1 Main St")
        {
            Reviews = [Review(5, verification: VerificationStatus.Pending), Review(1, verification: VerificationStatus.Rejected), Review(3)]
        };
        Assert.Equal(3.0, property.GetSummary().OverallAverage, 3);
    }

    [Fact]
    public void Would_rent_again_ignores_reviews_that_did_not_answer()
    {
        var property = new LandlordProperty("Acme", "1 Main St")
        {
            Reviews = [Review(4, true), Review(4, true), Review(2, false), Review(3)]
        };
        Assert.Equal(2.0 / 3, property.GetSummary().WouldRentAgainShare!.Value, 3);
    }

    [Fact]
    public void Top_tags_are_counted_once_per_review_and_sorted()
    {
        var property = new LandlordProperty("Acme", "1 Main St")
        {
            Reviews =
            [
                Review(2, tags: ["Pests", "Slow repairs", "Pests"]),
                Review(2, tags: ["Pests"]),
                Review(4, tags: ["Quick repairs"])
            ]
        };
        var tags = property.GetSummary().TopTags!;
        Assert.Equal(("Pests", 2), tags[0]);
        Assert.Equal(3, tags.Count);
    }

    [Fact]
    public void Reviews_saved_before_tags_existed_still_load()
    {
        // Shape of landlords.json written by earlier versions of the app.
        const string oldJson = """
            [{"LandlordOrManager":"Maple Street Management","PropertyAddress":"124 Maple St",
              "Reviews":[{"Maintenance":2,"Communication":2,"Habitability":3,"LeaseFairness":3,
                          "Pros":"Close to transit.","Cons":"AC repair took 3 weeks.","TenancyStatus":"Former tenant",
                          "SubmittedOn":"2026-09-01T00:00:00","Verification":"None","ProofType":null}]}]
            """;
        var loaded = JsonSerializer.Deserialize<List<LandlordProperty>>(oldJson)!;
        var review = Assert.Single(loaded[0].Reviews);
        Assert.Null(review.Tags);
        Assert.Null(review.WouldRentAgain);
        Assert.Equal(2.5, review.OverallScore, 3);
    }

    [Fact]
    public void New_fields_round_trip_through_json()
    {
        var property = new LandlordProperty("Acme", "1 Main St") { Reviews = [Review(4, true, tags: ["Deposit returned"])] };
        var json = JsonSerializer.Serialize(new List<LandlordProperty> { property });
        var review = JsonSerializer.Deserialize<List<LandlordProperty>>(json)![0].Reviews[0];
        Assert.True(review.WouldRentAgain);
        Assert.Equal(["Deposit returned"], review.Tags);
    }

    [Fact]
    public void Every_tag_is_either_positive_or_negative()
    {
        Assert.Empty(ReviewTags.Positive.Intersect(ReviewTags.Negative));
        Assert.All(ReviewTags.Negative, t => Assert.True(ReviewTags.IsNegative(t)));
        Assert.All(ReviewTags.Positive, t => Assert.False(ReviewTags.IsNegative(t)));
    }

    [Theory]
    [InlineData("10 Main St Apt 4B")]
    [InlineData("10 Main St, #4B")]
    [InlineData("10 Main St, Unit 4B")]
    public void Unit_numbers_never_reach_the_shared_address(string typed)
    {
        Assert.Equal("10 Main St", PropertyStore.BuildingAddress(typed));
        Assert.Equal("10 main street", PropertyStore.AddressKey(typed));
    }

    [Fact]
    public void Invented_review_is_removed_and_real_ones_stay()
    {
        var fake = new TenantReview(2, 2, 3, 3, "Close to transit.", "AC repair took 3 weeks in July.");
        var real = new TenantReview(4, 4, 4, 4, "Quiet.", "");
        var only = new List<LandlordProperty> { new("Maple Street Management", "124 Maple St") { Reviews = [fake] } };
        Assert.True(PropertyStore.RemoveInventedReview(only));
        Assert.Empty(only);

        var mixed = new List<LandlordProperty> { new("Maple Street Management", "124 Maple St") { Reviews = [fake, real] } };
        Assert.True(PropertyStore.RemoveInventedReview(mixed));
        Assert.Equal(real, Assert.Single(mixed[0].Reviews));
        Assert.False(PropertyStore.RemoveInventedReview(mixed));
    }
}
