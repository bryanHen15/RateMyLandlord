using System.Text.Json;
using RateMyLandlord.Maui;

namespace RateMyLandlord.Tests;

/// <summary>Answers shaped like GeoSearch's, trimmed from real ones seen on 29 December 2026.</summary>
public class BuildingMatchTests
{
    private static (string Number, string Street, string Borough, string Area, string Zip) At(
        string number, string street, string borough, string area = "", string zip = "") => (number, street, borough, area, zip);

    private static BuildingMatch? Pick(string typed, params (string Number, string Street, string Borough, string Area, string Zip)[] results) =>
        NycPublicRecords.PickBuilding(typed, JsonSerializer.SerializeToElement(new
        {
            features = results.Select((r, i) => new
            {
                properties = new
                {
                    housenumber = r.Number, street = r.Street, borough = r.Borough, neighbourhood = r.Area, postalcode = r.Zip,
                    name = $"{r.Number} {r.Street}", label = $"{r.Number} {r.Street}, {r.Borough}, NY, USA",
                    addendum = new { pad = new { bbl = $"200000000{i}", bin = $"200000{i}" } }
                }
            })
        }));

    private static readonly (string, string, string, string, string) Sedgwick =
        ("1520", "SEDGWICK AVENUE", "Bronx", "Morris Heights", "10453");

    [Theory]
    [InlineData("1520 Sedgwick Ave, Bronx")]
    [InlineData("1520 SEDGWICK AVENUE, Bronx, NY 10453")]
    [InlineData("1520 Sedgwick Ave Bronx NY")]
    [InlineData("1520 Sedgwick, Bronx")]
    [InlineData("1520 Sedgewick Ave, Bronx")]
    [InlineData("1520 Sedgwick Ave")]
    [InlineData("1520 Sedgwick Ave, 10453")]
    [InlineData("1520 Sedgwick Ave, Morris Heights")]
    public void The_building_meant_is_found(string typed) =>
        Assert.Equal("1520 Sedgwick Avenue, Bronx", Pick(typed, Sedgwick)?.Address);

    [Theory]
    [InlineData("1520 Sedgwick Avenue, Brooklyn")]
    [InlineData("1520 Sedgwick Ave, Yonkers, NY")]
    [InlineData("1520 Sedgwick Ave, Los Angeles, CA 90001")]
    [InlineData("1520 Sedgwick Road, Bronx")]
    [InlineData("1520 Sedgwick Ave, New York, NY")]
    [InlineData("1520 Sedgwick Ave, 10001")]
    [InlineData("1521 Sedgwick Ave, Bronx")]
    public void Another_street_or_town_is_not(string typed) => Assert.Null(Pick(typed, Sedgwick));

    [Theory]
    [InlineData("10 Main St, Yonkers, NY", "10", "MAIN STREET", "Brooklyn")]
    [InlineData("350 Nonexistent Street, Bronx", "350", "MANIDA STREET", "Bronx")]
    [InlineData("500 Oak Avenue, Bronx", "500", "OAK POINT AVENUE", "Bronx")]
    [InlineData("75 Broadway, Boston", "75", "BROADWAY", "Manhattan")]
    [InlineData("200 Grant Ave, Bronx", "200", "GRAND AVENUE", "Bronx")]
    public void Look_alike_results_are_refused(string typed, string number, string street, string borough) =>
        Assert.Null(Pick(typed, At(number, street, borough)));

    [Fact]
    public void A_borough_or_new_york_chooses_between_two_of_a_kind()
    {
        var manhattan = At("350", "5 AVENUE", "Manhattan", "Midtown West", "10118");
        var brooklyn = At("350", "5 AVENUE", "Brooklyn", "Park Slope", "11215");
        Assert.Equal("Manhattan", Pick("350 5th Ave, New York, NY", brooklyn, manhattan)?.Borough);
        Assert.Equal("Manhattan", Pick("350 Fifth Avenue, Manhattan", brooklyn, manhattan)?.Borough);
        Assert.Equal("Brooklyn", Pick("350 5th Ave, Brooklyn", manhattan, brooklyn)?.Borough);
        Assert.Null(Pick("350 5th Ave", manhattan, brooklyn)); // which one? ask, don't guess
    }

    [Fact]
    public void East_and_west_are_not_guessed()
    {
        var east = At("100", "EAST 42 STREET", "Manhattan");
        var west = At("100", "WEST 42 STREET", "Manhattan");
        Assert.Null(Pick("100 42nd St, Manhattan", east, west));
        Assert.Equal("100 West 42 Street, Manhattan", Pick("100 W 42nd St, Manhattan", east, west)?.Address);
        Assert.Equal("100 East 42 Street, Manhattan", Pick("100 42nd St, Manhattan", east)?.Address);
    }

    [Fact]
    public void One_street_listed_under_several_spellings_is_one_street() =>
        Assert.NotNull(Pick("25 Saint Marks Place, Manhattan", At("25", "SAINT MARKS PLACE", "Manhattan"),
            At("25", "ST MARKS PLACE", "Manhattan"), At("25", "ST MARK'S PLACE", "Manhattan")));

    [Fact]
    public void Queens_numbers_and_neighbourhoods()
    {
        var parsons = At("89-14", "PARSONS BOULEVARD", "Queens", "Jamaica", "11432");
        Assert.NotNull(Pick("89-14 Parsons Blvd, Jamaica, NY", parsons));
        Assert.NotNull(Pick("89-14 Parsons Blvd, Queens", parsons));
        Assert.Null(Pick("89-14 Parsons Blvd, Flushing", parsons));
    }
}

public class BuildingLookAlikeTests
{
    [Theory]
    [InlineData("500 Broadway", "BROADWAY TERRACE", "Manhattan")]
    [InlineData("10 Park Avenue", "PARK AVENUE SOUTH", "Manhattan")]
    [InlineData("10 Central Park", "CENTRAL PARK WEST", "Manhattan")]
    [InlineData("400 Clinton Place", "LINTON PLACE", "Bronx")]
    [InlineData("20 Sherman Avenue", "HERMAN AVENUE", "Bronx")]
    [InlineData("10 Broadway", "EAST BROADWAY", "Manhattan")]
    [InlineData("500 8th Street", "EAST 8 STREET", "Brooklyn")]
    public void A_different_street_is_refused(string typed, string street, string borough)
    {
        var number = typed.Split(' ')[0];
        Assert.Null(NycPublicRecords.PickBuilding(typed, Answer(number, street, borough)));
    }

    [Theory]
    [InlineData("500 Fordham Road, Bronx", "EAST FORDHAM ROAD", "Bronx")]
    [InlineData("500 149th Street, Bronx", "EAST 149 STREET", "Bronx")]
    [InlineData("500 Broadway Terrace", "BROADWAY TERRACE", "Manhattan")]
    public void A_direction_left_off_is_still_found(string typed, string street, string borough) =>
        Assert.NotNull(NycPublicRecords.PickBuilding(typed, Answer("500", street, borough)));

    private static JsonElement Answer(string number, string street, string borough) => JsonSerializer.SerializeToElement(new
    {
        features = new[]
        {
            new { properties = new { housenumber = number, street, borough, name = $"{number} {street}",
                addendum = new { pad = new { bbl = "2000000001", bin = "2000001" } } } }
        }
    });
}

public class FailedExtraLookupTests
{
    [Fact]
    public async Task A_timed_out_extra_gives_the_fallback_and_is_asked_again()
    {
        var cache = new Dictionary<string, Task<int>>();
        var calls = 0;
        Task<int> Load() => ++calls == 1 ? Task.FromException<int>(new TaskCanceledException()) : Task.FromResult(3);

        Assert.Equal(1, await NycPublicRecords.OrElse(NycPublicRecords.CachedAsync(cache, "a", Load), 1));
        Assert.Equal(3, await NycPublicRecords.OrElse(NycPublicRecords.CachedAsync(cache, "a", Load), 1));
    }
}
