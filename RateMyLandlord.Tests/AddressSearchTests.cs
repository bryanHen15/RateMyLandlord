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
