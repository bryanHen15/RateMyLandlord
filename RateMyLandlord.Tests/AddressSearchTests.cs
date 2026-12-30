using RateMyLandlord.Maui;

namespace RateMyLandlord.Tests;

public class AddressSearchTests
{
    [Theory]
    [InlineData("1520 Sedgwick Ave, Bronx")]
    [InlineData("1520 sedgwick avenue")]
    [InlineData("1520 Sedgwick")]
    public void Short_and_long_street_types_find_the_same_building(string query) =>
        Assert.True(PropertyStore.AddressMatches("1520 Sedgwick Avenue, Bronx", query));

    [Fact]
    public void Works_when_the_stored_address_is_the_short_one() =>
        Assert.True(PropertyStore.AddressMatches("10 Main St, Newark, NJ", "10 Main Street"));

    [Theory]
    [InlineData("1520 Sedgwick Road")]
    [InlineData(",")]
    public void Different_addresses_do_not_match(string query) =>
        Assert.False(PropertyStore.AddressMatches("1520 Sedgwick Avenue Bronx", query));
}

public class LooksLikeAddressTests
{
    [Theory]
    [InlineData("1520 Sedgwick Ave, Bronx")]
    [InlineData("89-14 Parsons Blvd")]
    [InlineData("12A Main St")]
    public void A_number_and_a_street_is_an_address(string text) => Assert.True(PropertyStore.LooksLikeAddress(text));

    [Theory]
    [InlineData("")]
    [InlineData("1520")]
    [InlineData("Sedgwick Avenue")]
    [InlineData("Oakwood Property Group")]
    public void Anything_else_is_not(string text) => Assert.False(PropertyStore.LooksLikeAddress(text));
}

public class AddressKeyTests
{
    [Theory]
    [InlineData("1520 Sedgwick Ave, Bronx")]
    [InlineData("1520 SEDGWICK AVENUE, Bronx")]
    [InlineData("1520 Sedgwick Avenue, Bronx, NY")]
    [InlineData("1520 Sedgwick Ave, Bronx, New York 10453")]
    [InlineData("1520 Sedgwick Ave, Bronx, NY 10453-1234, USA")]
    public void One_building_has_one_key(string typed) =>
        Assert.Equal("1520 sedgwick avenue bronx", PropertyStore.AddressKey(typed));

    [Theory]
    [InlineData("350 W 42nd St, Manhattan", "350 West 42 Street, New York, NY 10036")]
    [InlineData("115 Bloomfield St, Hoboken, NJ", "115 Bloomfield Street, Hoboken, New Jersey 07030")]
    public void Common_spellings_match(string one, string other) =>
        Assert.Equal(PropertyStore.AddressKey(one), PropertyStore.AddressKey(other));

    [Theory]
    [InlineData("10 Avenue E, Brooklyn", "10 Avenue East, Brooklyn")]
    [InlineData("10 Main St, Hoboken, NJ", "10 Main St, Newark, NJ")]
    [InlineData("10 Main St, Bronx", "12 Main St, Bronx")]
    [InlineData("89-14 Parsons Blvd, Queens", "8914 Parsons Blvd, Queens")]
    [InlineData("10 New York Ave, Brooklyn", "10 Manhattan Ave, Brooklyn")]
    public void Different_buildings_stay_apart(string one, string other) =>
        Assert.NotEqual(PropertyStore.AddressKey(one), PropertyStore.AddressKey(other));

    [Fact]
    public void Two_listings_of_one_building_are_merged_without_losing_reviews()
    {
        var first = new TenantReview(4, 4, 4, 4, "", "", Id: "a");
        var second = new TenantReview(2, 2, 2, 2, "", "", Id: "b");
        var list = new List<LandlordProperty>
        {
            new("Landlord not registered", "1520 Sedgwick Avenue, Bronx") { Reviews = [first] },
            new("Acme", "1520 Sedgwick Ave, Bronx, NY") { Reviews = [first, second] }
        };

        Assert.True(PropertyStore.MergeDuplicates(list));

        var only = Assert.Single(list);
        Assert.Equal("Acme", only.LandlordOrManager);
        Assert.Equal([first, second], only.Reviews);
        Assert.False(PropertyStore.MergeDuplicates(list));
    }
}

public class AddressCollisionTests
{
    [Theory]
    [InlineData("10 Steinway Street, Queens")]
    [InlineData("10 Sterling Place, Brooklyn")]
    [InlineData("10 Stewart Ave, Brooklyn")]
    [InlineData("1 United Nations Plaza, Manhattan")]
    [InlineData("10 Ste Marie St, Bronx")]
    public void Street_names_that_start_like_a_unit_word_are_kept(string address) =>
        Assert.Equal(address, PropertyStore.BuildingAddress(address));

    [Theory]
    [InlineData("10 Main St Apt 4B")]
    [InlineData("10 Main St Apt4")]
    [InlineData("10 Main St, Apt. #4")]
    [InlineData("10 Main St Unit B")]
    [InlineData("10 Main St, Apt PH")]
    [InlineData("10 Main St Apt Rear")]
    [InlineData("10 Main St Ste 200")]
    [InlineData("10 Main St #4")]
    [InlineData("10 Main St Apt Upper")]
    [InlineData("10 Main St Apt Left")]
    [InlineData("10 Main St Unit Garden")]
    [InlineData("10 Main St, 4B")]
    [InlineData("10 Main St 4B")]
    [InlineData("10 Main St, Apt. No. 4B")]
    [InlineData("10 Main St, 3rd floor")]
    [InlineData("10 Main St 2nd Fl")]
    [InlineData("10 Main St, Floor 2")]
    [InlineData("10 Main St, Rear")]
    public void Units_are_still_removed(string typed) =>
        Assert.Equal("10 Main St", PropertyStore.BuildingAddress(typed));

    [Theory]
    [InlineData("10 Main St, NJ 07030", "10 Main St, NJ 07102")]
    [InlineData("10 Broadway, NY 10004", "10 Broadway, NY 11249")]
    [InlineData("10 Main St 07030", "10 Main St 07102")]
    [InlineData("10 Main St, N.J. 07030", "10 Main St, N.J. 07102")]
    [InlineData("10 Broadway, N.Y. 10004", "10 Broadway, N.Y. 11249")]
    [InlineData("10 Broadway, New York 10004", "10 Broadway, New York 11249")]
    public void Without_a_town_the_zip_still_tells_buildings_apart(string one, string other) =>
        Assert.NotEqual(PropertyStore.AddressKey(one), PropertyStore.AddressKey(other));

    [Fact]
    public void A_borough_written_without_commas_still_drops_the_zip() =>
        Assert.Equal("1520 sedgwick avenue bronx", PropertyStore.AddressKey("1520 Sedgwick Ave Bronx NY 10453"));
}

public class SearchResultTests
{
    [Fact]
    public void Typing_the_state_and_zip_still_lists_the_building() =>
        Assert.True(PropertyStore.Matches(new LandlordProperty("Acme", "1520 Sedgwick Avenue, Bronx"),
            "1520 Sedgwick Ave, Bronx, NY 10453"));
}

/// <summary>The database works out the same key: supabase/tests/safety_test.sql reads this file too.</summary>
public class SharedAddressKeyTests
{
    [Fact]
    public void The_app_agrees_with_every_shared_case()
    {
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "address_cases.tsv"));
        Assert.True(lines.Length >= 30);
        Assert.All(lines, line =>
        {
            var parts = line.Split('\t');
            Assert.Equal(parts[0], PropertyStore.AddressKey(parts[1]));
        });
    }
}

/// <summary>The database refuses what the app takes off, so both read the same list (see safety_test.sql).</summary>
public class SharedUnitTests
{
    public static IEnumerable<object[]> Cases() =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "unit_cases.tsv"))
            .Where(line => line.Contains('\t'))
            .Select(line => line.Split('\t'))
            .Select(parts => new object[] { parts[1], parts[0] });

    [Theory]
    [MemberData(nameof(Cases))]
    public void Unit_details_come_off_and_nothing_else_does(string typed, string kept)
    {
        Assert.Equal(kept, NycPublicRecords.CleanAddress(typed));
        Assert.True(NycPublicRecords.HasOnlyAddressCharacters(kept));
    }

    [Fact]
    public void Look_alike_characters_are_made_plain_or_refused()
    {
        Assert.Equal("89-14 Saint Mark's Place", NycPublicRecords.CleanAddress("89\u201314\u00A0Saint Mark\u2019s\u200B Place"));
        Assert.False(NycPublicRecords.HasOnlyAddressCharacters("10 Main St\u05B0"));
    }
}
