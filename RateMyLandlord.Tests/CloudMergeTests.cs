using RateMyLandlord.Maui;

namespace RateMyLandlord.Tests;

public class CloudMergeTests
{
    private const string Me = "user-me";
    private const string Key = "10 main st";

    private static CloudReview Remote(string id, string author, int score = 4, string key = Key) =>
        new(id, key, author, score, score, score, score, "", "", "Former tenant", ["Pests"], true, "Verified", "Lease",
            new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));

    private static TenantReview Local(string id, bool synced, bool mine = true) =>
        new(3, 3, 3, 3, "", "", "Current tenant", DateTime.Now, Id: id, IsMine: mine, Synced: synced);

    [Fact]
    public void Adds_remote_buildings_and_reviews()
    {
        var local = new List<LandlordProperty>();
        CloudSync.Merge(local, [new CloudProperty(Key, "10 Main St", "Acme")], [Remote("r1", "someone-else")], Me);

        var property = Assert.Single(local);
        var review = Assert.Single(property.Reviews);
        Assert.False(review.IsMine);
        Assert.True(review.Synced);
        Assert.Equal(VerificationStatus.Verified, review.Verification);
        Assert.Equal(["Pests"], review.Tags);
    }

    [Fact]
    public void Matches_buildings_by_address_key_and_marks_own_reviews()
    {
        var local = new List<LandlordProperty> { new("Acme", "10 Main St.") };
        CloudSync.Merge(local, [new CloudProperty(Key, "10 Main St", "Acme")], [Remote("r1", Me)], Me);

        Assert.Single(local);
        Assert.True(Assert.Single(local[0].Reviews).IsMine);
    }

    [Fact]
    public void Remote_copy_replaces_local_copy_with_same_id()
    {
        var local = new List<LandlordProperty> { new("Acme", "10 Main St") { Reviews = [Local("r1", synced: false)] } };
        CloudSync.Merge(local, [], [Remote("r1", Me, score: 5)], Me);

        var review = Assert.Single(local[0].Reviews);
        Assert.Equal(5, review.Maintenance);
        Assert.True(review.Synced);
    }

    [Fact]
    public void Keeps_unsent_reviews_and_drops_ones_removed_on_the_server()
    {
        var local = new List<LandlordProperty>
        {
            new("Acme", "10 Main St") { Reviews = [Local("unsent", synced: false), Local("deleted", synced: true, mine: false)] }
        };
        CloudSync.Merge(local, [], [], Me);

        Assert.Equal("unsent", Assert.Single(local[0].Reviews).Id);
    }

    [Fact]
    public void Uploaded_reviews_omit_server_controlled_fields()
    {
        var cloud = CloudReview.From(Key, Local("r1", synced: false) with { Verification = VerificationStatus.Verified });
        Assert.Null(cloud.AuthorId);
        Assert.Null(cloud.Verification);
        Assert.Null(cloud.CreatedAt);
    }

    [Fact]
    public void Old_reviews_get_ids()
    {
        var list = new List<LandlordProperty> { new("Acme", "1 Main St") { Reviews = [new TenantReview(1, 1, 1, 1, "", "")] } };
        Assert.True(PropertyStore.EnsureIds(list));
        Assert.False(string.IsNullOrEmpty(list[0].Reviews[0].Id));
        Assert.False(PropertyStore.EnsureIds(list));
    }
}
