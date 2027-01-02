using System.Text.Json;
using RateMyLandlord.Maui;

namespace RateMyLandlord.Tests;

public class NjPublicRecordsTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string Candidate(string number, string street, string city, string zip, string type = "PointAddress") => $$$"""
        {"location":{"x":-74.03,"y":40.74},"attributes":{"Addr_type":"{{{type}}}","AddNum":"{{{number}}}","StAddr":"{{{number}}} {{{street}}}",
        "City":"{{{city}}}","Postal":"{{{zip}}}","Addr_Block":"200","Addr_Lot":"7"}}
        """;

    private static JsonElement Response(params string[] candidates) => Json($$"""{"candidates":[{{string.Join(",", candidates)}}]}""");

    [Theory]
    [InlineData("35 Bloomfield St, Hoboken, NJ", true, false)]
    [InlineData("35 Bloomfield St, Hoboken, New Jersey 07030", true, false)]
    [InlineData("35 Bloomfield St 07030", true, false)]
    [InlineData("100 60th St, West New York, NJ", true, false)]
    [InlineData("100 60th St, West New York", false, false)]
    [InlineData("10 New Jersey Ave, Brooklyn", false, true)]
    [InlineData("350 5th Ave, New York, NY 10118", false, true)]
    [InlineData("89-14 Parsons Blvd, Queens", false, true)]
    [InlineData("11-35 Bloomfield street", false, false)]
    public void Reads_the_state_from_the_end_of_the_address(string address, bool newJersey, bool newYork)
    {
        Assert.Equal(newJersey, AddressRegion.IsNewJersey(address));
        Assert.Equal(newYork, AddressRegion.IsNewYork(address));
    }

    [Theory]
    [InlineData("35 Bloomfield St, Hoboken", true)]
    [InlineData("35 Bloomfield St apt 2, Hoboken", true)]
    [InlineData("1520 Sedgwick Ave", false)]
    [InlineData("60-12 Myrtle Ave, Ridgewood", false)] // also a Queens neighborhood
    [InlineData("1520 Sedgwick Ave, Bronx", false)]
    public void Tries_new_jersey_first_only_when_a_town_may_be_named(string address, bool expected) =>
        Assert.Equal(expected, AddressRegion.MayNameNewJerseyTown(address));

    [Fact]
    public void An_apartment_building_listed_with_one_home_shows_no_count() =>
        Assert.Null(NjPublicRecords.Summarize([new("4C", 1, 1920, null)], "1", "2")!.Homes);

    [Fact]
    public void Matches_despite_abbreviations_units_and_case()
    {
        var match = NjPublicRecords.PickCandidate("115 bloomfield st apt 3, hoboken nj", Response(Candidate("115", "Bloomfield Street", "Hoboken", "07030")));
        Assert.Equal("115 Bloomfield Street, Hoboken, NJ 07030", match?.Address);
        Assert.True(match?.IsExact);
    }

    [Fact]
    public void Range_keeps_the_typed_number_and_says_what_it_matched()
    {
        var match = NjPublicRecords.PickCandidate("11-35 Bloomfield Street, Hoboken, NJ",
            Response(Candidate("35", "Bloomfield Street", "Hoboken", "07030", "StreetAddress")));
        Assert.Equal("11-35 Bloomfield Street, Hoboken, NJ 07030", match?.Address);
        Assert.Equal("35 Bloomfield Street, Hoboken, NJ 07030", match?.MatchedTo);
        Assert.False(match?.IsExact);
    }

    [Theory]
    [InlineData("10 Main St, Montclair, NJ", "10", "Main Street", "West Orange")]       // other town
    [InlineData("55 Highland Ave, Toms River, NJ", "55", "Highland Parkway", "Toms River")] // other street
    [InlineData("9 Bloomfield St, Hoboken, NJ", "19", "Bloomfield Street", "Hoboken")]  // other number
    [InlineData("35 Bloomfield St, NJ", "35", "Bloomfield Street", "Hoboken")]          // no town given
    public void Rejects_near_misses(string typed, string number, string street, string city) =>
        Assert.Null(NjPublicRecords.PickCandidate(typed, Response(Candidate(number, street, city, "07052"))));

    [Fact]
    public void Zip_can_stand_in_for_the_town() =>
        Assert.NotNull(NjPublicRecords.PickCandidate("115 Bloomfield St, 07030", Response(Candidate("115", "Bloomfield Street", "Hoboken", "07030"))));

    [Fact]
    public void Suggestions_keep_the_typed_number_and_drop_other_numbers()
    {
        var response = Json("""
            {"suggestions":[{"text":"1135 Bloomfield Street, Hoboken, NJ, 07030"},
                            {"text":"11 Bloomfield Street, Hoboken, NJ, 07030"},
                            {"text":"35 Bloomfield Street, Hoboken, NJ, 07030"}]}
            """);
        Assert.Equal(["11-35 Bloomfield Street, Hoboken, NJ 07030"], NjPublicRecords.PickSuggestions("11-35 Bloomfield street", response));
    }

    [Fact]
    public void Condo_units_add_up_without_the_common_area()
    {
        var facts = NjPublicRecords.Summarize(
            [new("15F", 0, 0, null), new("2", 1, 1901, "C0001"), new("2", 1, 1901, "C0002"), new("2", 1, 0, "C0003")], "188", "36");
        Assert.Equal(("Condo building", 1901, 3), (facts!.PropertyType, facts.YearBuilt, facts.Homes));
    }

    [Fact]
    public void Placeholder_values_are_left_out()
    {
        var facts = NjPublicRecords.Summarize([new("15C", 1, 0, null)], "24", "56");
        Assert.False(facts!.HasDetails);
        Assert.Null(NjPublicRecords.Summarize([], "24", "56"));
    }

    [Theory]
    [InlineData("115 Bloomfield Street, Hoboken, NJ 07030", "115 Bloomfield")]
    [InlineData("11-35 Bloomfield St, Hoboken, NJ 07030", "11-35 Bloomfield")]
    [InlineData("20 Kennedy Boulevard East, Weehawken, NJ 07086", "20 Kennedy")]
    [InlineData("12 Court Street, Newark, NJ 07102", "12 Court")]
    [InlineData("100 Avenue C, Bayonne, NJ 07002", "100 Avenue C")]
    [InlineData("10 Broadway, Bayonne, NJ 07002", "10 Broadway")]
    [InlineData("1 Boulevard East, Weehawken, NJ 07086", "1 Boulevard East")]
    public void State_search_gets_the_number_and_street_name(string address, string typed) =>
        Assert.Equal(typed, NjPublicRecords.StateSearchStreet(new NjBuilding(address, address, true, 0, 0, null, null)));

    [Theory]
    [InlineData("HUDSON", "HOBOKEN CITY", "HOBOKEN CITY")]
    [InlineData("HUDSON", "UNION CITY CITY", "UNION CITY (H)")]
    [InlineData("HUNTERDON", "FRANKLIN TWP", "FRANKLIN TWP (H)")]
    [InlineData("SOMERSET", "FRANKLIN TWP", "FRANKLIN TWP (S)")]
    [InlineData("BERGEN", "WASHINGTON TWP", "WASHINGTON TWP (BE)")]
    [InlineData("ESSEX", "MONTCLAIR TWP", "MONTCLAIR TOWN")]
    [InlineData("BERGEN", "FAIRLAWN BORO", "FAIR LAWN BORO")]
    [InlineData("HUDSON", "SOMEWHERE CITY CITY", "SOMEWHERE CITY")]
    [InlineData(null, null, null)]
    public void State_search_town_is_named_as_the_state_lists_it(string? county, string? parcelTown, string? shown) =>
        Assert.Equal(shown, NjPublicRecords.StateSearchTown(new NjPropertyFacts(null, null, null, "1", "2", parcelTown, county)));

    [Fact]
    public void Share_text_includes_facts_but_not_the_placeholder_landlord()
    {
        var building = new NjBuilding("115 Bloomfield Street, Hoboken, NJ 07030", "115 Bloomfield Street, Hoboken, NJ 07030", true, 0, 0, "200", "7");
        var report = new NjPropertyReport(building, new NjPropertyFacts("Residential (1–4 homes)", 1901, 3, "200", "7"));
        var text = ShareText.ForBuilding(new LandlordProperty(NjPublicRecords.UnknownLandlord, building.Address), null, report);
        Assert.Contains("New Jersey records: Residential (1–4 homes), built 1901, 3 homes.", text);
        Assert.DoesNotContain("Managed by", text);
    }
}
