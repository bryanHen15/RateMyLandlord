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
