using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Reservely.Search.Api;
using Reservely.Search.Api.Domain;
using Reservely.Search.Api.Features.SearchFlights;
using Xunit;

namespace Reservely.Search.IntegrationTests;

public class QueryContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 1, 0, 0, TimeSpan.Zero);
    private const string Cairo = "o4VN8a5mKMcUd4QyKK7BpPNwfsnnQHiG0DOQOVtsWnQ";
    private static readonly string London = new('A', 43);

    [Fact]
    public void IdentityUsesCanonicalCountryAndCity()
    {
        Assert.Equal(Cairo, Place.From(" Egypt ", "CAIRO").Id);
        Assert.Equal(Cairo, Place.From("Egypt", "Cairo").Id);
        Assert.NotEqual(Cairo, Place.From("USA", "Cairo").Id);
        Assert.Equal(Place.From("USA", "New York").Id, Place.From("usa", "new   YORK").Id);
        Assert.Equal(Place.From("Canada", "Montréal").Id, Place.From("Canada", "Montre\u0301al").Id);
    }

    [Fact]
    public void TranslationPreservesIdentityAndUnknownNames()
    {
        var place = Place.From("Egypt", "Cairo");
        Assert.Equal(new CityHit(Cairo, "القاهرة", "مصر", "القاهرة، مصر"), place.Localize("ar"));
        Assert.Equal(Cairo, Place.From("مصر", "القاهرة").Id);
        Assert.Equal("Port Said", Place.From("Egypt", "Port Said").Localize("ar").City);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(9)]
    public void AcceptsBoundaryCountsWithDefaults(int passengers)
    {
        var value = Assert.IsType<FlightQuery>(Parse("passengers", passengers.ToString()).Value);
        Assert.Equal((passengers, 1, 20, "departure"), (value.Passengers, value.Page, value.PageSize, value.Sort));
    }

    [Theory]
    [InlineData("passengers", "0")]
    [InlineData("passengers", "10")]
    [InlineData("passengers", "1\0")]
    [InlineData("cabin", "0\0")]
    [InlineData("page", "1\0")]
    [InlineData("pageSize", "20\0")]
    [InlineData("date", "2027-02-29")]
    [InlineData("date", "2026-12-14")]
    [InlineData("from", "invalid")]
    [InlineData("from", Cairo + "=")]
    [InlineData("from", "o4VN8a5mKMcUd4QyKK7BpPNwfsnnQHiG0DOQOVtsWnR")]
    [InlineData("to", Cairo)]
    [InlineData("cabin", "3")]
    [InlineData("page", "51")]
    [InlineData("page", "2147483647")]
    [InlineData("pageSize", "51")]
    [InlineData("minPrice", "-1")]
    [InlineData("maxPrice", "1.001")]
    [InlineData("minPrice", "1,00")]
    [InlineData("maxPrice", "10000000000000000")]
    [InlineData("sort", "PriceAsc")]
    [InlineData("Sort", "departure")]
    [InlineData("other", "x")]
    public void RejectsInvalidField(string key, string input)
    {
        var result = Parse(key, input);
        Assert.Null(result.Value);
        Assert.Contains(key, result.Errors.Keys);
    }

    [Fact]
    public void RejectsDuplicateParameters() =>
        Assert.Contains("page", Parse("page", new StringValues(["1","2"])).Errors.Keys);

    [Fact]
    public void ConvertsMaximumPriceExactly() =>
        Assert.Equal(999999999999999999L, Parse("maxPrice", "9999999999999999.99").Value?.MaxPriceMinor);

    [Fact]
    public void SuggestionsNormalizePrefixAndCheckBounds()
    {
        QueryResult<CityQuery> Suggest(string prefix) => QueryParser.Cities(new QueryCollection(new Dictionary<string, StringValues>() { ["q"] = prefix }));
        Assert.Equal(new CityQuery("NEW Y", "en"), Suggest(" New  Y ").Value);
        Assert.Contains("q", Suggest(" x ").Errors.Keys);
        Assert.Contains("q", Suggest(new string('a', 65)).Errors.Keys);
    }

    [Fact]
    public void UnknownRoleCannotStart() =>
        Assert.Throws<InvalidOperationException>(() => SearchOptions.ParseRole("unknown"));

    private static QueryResult<FlightQuery> Parse(string key, StringValues value)
    {
        Dictionary<string, StringValues> fields = new()
        {
            ["from"] = Cairo, ["to"] = London, ["date"] = "2026-12-15", ["passengers"] = "1"
        };
        fields[key] = value;
        return QueryParser.Flights(new QueryCollection(fields), Now);
    }
}
