using RateMyLandlord.Maui;

namespace RateMyLandlord.Tests;

public class CloudMergeTests
{
    private const string Key = "10 main street";

    private static CloudReview Remote(string id, bool mine = false, int score = 4, string key = Key) =>
        new(id, key, score, score, score, score, "", "", "Former tenant", ["Pests"], true, "Verified", "Lease",
            new DateTime(2026, 5, 1), mine);

    private static TenantReview Local(string id, bool synced, bool mine = true) =>
        new(3, 3, 3, 3, "", "", "Current tenant", DateTime.Now, Id: id, IsMine: mine, Synced: synced);

    [Fact]
    public void Adds_remote_buildings_and_reviews()
    {
        var local = new List<LandlordProperty>();
        CloudSync.Merge(local, [new CloudProperty(Key, "10 Main St", "Acme")], [Remote("r1")]);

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
        CloudSync.Merge(local, [new CloudProperty(Key, "10 Main St", "Acme")], [Remote("r1", mine: true)]);

        Assert.Single(local);
        Assert.True(Assert.Single(local[0].Reviews).IsMine);
    }

    [Fact]
    public void Remote_copy_replaces_local_copy_with_same_id()
    {
        var local = new List<LandlordProperty> { new("Acme", "10 Main St") { Reviews = [Local("r1", synced: true)] } };
        CloudSync.Merge(local, [], [Remote("r1", mine: true, score: 5)]);

        var review = Assert.Single(local[0].Reviews);
        Assert.Equal(5, review.Maintenance);
        Assert.True(review.Synced);
    }

    [Fact]
    public void An_edit_that_has_not_uploaded_is_not_overwritten()
    {
        var local = new List<LandlordProperty> { new("Acme", "10 Main St") { Reviews = [Local("r1", synced: false)] } };
        CloudSync.Merge(local, [], [Remote("r1", mine: true, score: 5) with { IsHidden = true }]);

        var review = Assert.Single(local[0].Reviews);
        Assert.Equal(3, review.Maintenance);
        Assert.False(review.Synced);
        Assert.True(review.IsHidden); // what only the server knows still arrives
    }

    [Fact]
    public void Keeps_unsent_reviews_and_drops_ones_removed_on_the_server()
    {
        var local = new List<LandlordProperty>
        {
            new("Acme", "10 Main St") { Reviews = [Local("unsent", synced: false), Local("deleted", synced: true, mine: false)] }
        };
        CloudSync.Merge(local, [], []);

        Assert.Equal("unsent", Assert.Single(local[0].Reviews).Id);
    }

    [Fact]
    public void Uploaded_reviews_omit_server_controlled_fields()
    {
        var cloud = CloudReview.From(Key, Local("r1", synced: false) with { Verification = VerificationStatus.Verified });
        Assert.Null(cloud.IsMine);
        Assert.Null(cloud.Verification);
        Assert.Null(cloud.CreatedMonth);
    }

    [Fact]
    public void Old_reviews_get_ids()
    {
        var list = new List<LandlordProperty> { new("Acme", "1 Main St") { Reviews = [new TenantReview(1, 1, 1, 1, "", "")] } };
        Assert.True(PropertyStore.EnsureIds(list));
        Assert.False(string.IsNullOrEmpty(list[0].Reviews[0].Id));
        Assert.False(PropertyStore.EnsureIds(list));
    }

    [Fact]
    public void A_server_key_that_differs_from_the_apps_still_lands_on_the_same_listing()
    {
        var local = new List<LandlordProperty> { new("Landlord not registered", "10 Main St") };
        CloudSync.Merge(local, [new CloudProperty("server-key", "10 Main St", "Acme")], [Remote("r1", key: "server-key")]);

        var property = Assert.Single(local);
        Assert.Equal("Acme", property.LandlordOrManager);
        Assert.Equal("r1", Assert.Single(property.Reviews).Id);
    }

    [Fact]
    public void One_unreadable_row_does_not_stop_the_others()
    {
        var rows = System.Text.Json.JsonSerializer.Deserialize<List<System.Text.Json.JsonElement>>(
            """[{"id":"a","property_key":"k","tags":[["x"]]},{"id":"b","property_key":"k","tags":["Pests",null]}]""")!;

        var review = Assert.Single(CloudSync.Readable<CloudReview>(rows));

        Assert.Equal("b", review.Id);
        Assert.Equal(["Pests"], review.ToReview().Tags);
    }
}
