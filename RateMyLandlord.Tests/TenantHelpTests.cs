using RateMyLandlord.Maui;

namespace RateMyLandlord.Tests;

public class TenantHelpTests
{
    [Theory]
    [InlineData(1901, true)]
    [InlineData(1977, true)]
    [InlineData(null, true)]
    [InlineData(1978, false)]
    [InlineData(2000, false)]
    public void Lead_paint_is_raised_only_for_buildings_that_may_predate_1978(int? year, bool shown) =>
        Assert.Equal(shown, TenantHelp.NewJersey(year).Any(i => i.Text.StartsWith("Lead paint")));

    [Fact]
    public void Every_line_links_to_an_official_page()
    {
        var items = TenantHelp.NewJersey(null).Concat(TenantHelp.NewYorkCity()).ToList();
        Assert.All(items, i =>
        {
            var url = new Uri(i.Url);
            Assert.Equal("https", url.Scheme);
            Assert.True(url.Host == "nj.gov" || url.Host.EndsWith(".nj.gov") || url.Host.EndsWith(".nyc.gov"), i.Url);
        });
    }
}
