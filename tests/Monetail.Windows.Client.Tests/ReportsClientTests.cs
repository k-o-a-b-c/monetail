using System.Net;
using System.Text;
using Monetail.Windows.Authentication;
using Xunit;
using Fixture = Monetail.Windows.Client.Tests.ReceiptsClientTests.Fixture;

namespace Monetail.Windows.Client.Tests;

public sealed class ReportsClientTests
{
    private const string Row = """{"income":"9223372036854775807","expense":"0","net":null}""";
    private static string Body(int count = 12, string row = Row, string? annual = null) =>
        """{"months":[""" + string.Join(",", Enumerable.Repeat(row, count)) + """],"annual":""" +
        (annual ?? Row) + """ ,"future":{"value":false}}""";
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
        { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 9999)]
    public async Task OneAnnualRequestReadsFixedMonthsAndAnnualIndependently(bool filtered, int year)
    {
        var ledger = Guid.NewGuid();
        Guid? owner = filtered ? Guid.NewGuid() : null;
        using var f = new Fixture(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"/ledgers/{ledger:D}/reports/cash-flow?year={(year == 1 ? "0001" : "9999")}" +
                (filtered ? $"&ownerPersonId={owner:D}" : ""), request.RequestUri!.PathAndQuery);
            return Json(Body(annual: """{"income":null,"expense":"-9223372036854775808","net":"1"}"""));
        });
        var result = await f.Api.GetCashFlowAsync(ledger, year, owner);
        Assert.Single(f.Requests);
        Assert.Equal(12, result.Months.Length);
        Assert.All(result.Months, row => { Assert.Equal(long.MaxValue, row.Income); Assert.Equal(0L, row.Expense); Assert.Null(row.Net); });
        Assert.Null(result.Annual.Income);
        Assert.Equal(long.MinValue, result.Annual.Expense);
        Assert.Equal(1L, result.Annual.Net);
    }

    [Theory]
    [InlineData(11, Row, Row)]
    [InlineData(13, Row, Row)]
    [InlineData(12, "null", Row)]
    [InlineData(12, Row, "null")]
    [InlineData(12, """{"income":"0","expense":"0"}""", Row)]
    [InlineData(12, Row, """{"income":0,"expense":null,"net":"0"}""")]
    [InlineData(12, """{"income":"9223372036854775808","expense":"0","net":"0"}""", Row)]
    [InlineData(12, """{"income":"0","expense":"0","net":"0","net":null}""", Row)]
    public async Task MalformedTableIsNeverReturnedAsEmptyOrZero(int count, string row, string annual)
    {
        using var f = new Fixture(_ => Json(Body(count, row, annual)));
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.GetCashFlowAsync(Guid.NewGuid(), 2026, null));
    }

    private const string Months = """[null,"0","1","2","3","4","5","6","7","8","9","-9223372036854775808"]""";
    private const string Total = """{"months":""" + Months + ""","annual":"9223372036854775807"}""";
    private const string Category = """{"categoryId":"10000000-0000-4000-8000-000000000001","months":""" + Months + ""","annual":null}""";
    private static string Categories(string rows, string total = Total) =>
        """{"categories":[""" + rows + """],"total":""" + total + "}";

    [Theory]
    [InlineData(0, false, false, "")]
    [InlineData(0, true, false, "&exactMatch=true")]
    [InlineData(1, false, true, "&personIds=00000000-0000-4000-8000-000000000001&onePerson=true")]
    [InlineData(2, true, false, "&personIds=00000000-0000-4000-8000-000000000001,00000000-0000-4000-8000-000000000002&exactMatch=true")]
    public async Task CategoryReportSendsOnlySelectedConditionsAndKeepsIndependentTotal(int count, bool exact, bool share, string suffix)
    {
        var ledger = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var people = Enumerable.Range(1, count).Reverse().Select(i => Guid.Parse($"00000000-0000-4000-8000-{i:D12}")).ToHashSet();
        using var f = new Fixture(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"/ledgers/{ledger:D}/reports/categories?year=0001&ownerPersonId={owner:D}" + suffix, request.RequestUri!.PathAndQuery);
            return Json(Categories(Category));
        });

        var result = await f.Api.GetCategoryReportAsync(ledger, 1, owner, people, exact, share);
        var row = Assert.Single(result.Categories);
        Assert.Null(row.Months[0]);
        Assert.Equal(0L, row.Months[1]);
        Assert.Equal(long.MinValue, row.Months[11]);
        Assert.Null(row.Annual);
        Assert.Equal(long.MaxValue, result.Total.Annual);
        Assert.Single(f.Requests);
    }

    [Fact]
    public async Task LargePersonSelectionIsNotSplitTruncatedOrRetriedOnUriTooLong()
    {
        var people = Enumerable.Range(1, 250).Select(i => new Guid(i, 0, 0, new byte[8])).ToHashSet();
        using var f = new Fixture(request =>
        {
            Assert.Equal("?year=2026&personIds=" + string.Join(",", people.Order()), request.RequestUri!.Query);
            return new HttpResponseMessage(HttpStatusCode.RequestUriTooLong);
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() =>
            f.Api.GetCategoryReportAsync(Guid.NewGuid(), 2026, null, people, false, false));
        Assert.Single(f.Requests);
    }

    [Fact]
    public async Task InvalidCategoryFiltersNeverSendHttp()
    {
        using var f = new Fixture(_ => throw new InvalidOperationException());
        var ledger = Guid.NewGuid();
        await Assert.ThrowsAsync<ArgumentException>(() => f.Api.GetCategoryReportAsync(ledger, 1, null, new HashSet<Guid> { Guid.Empty }, false, false));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Api.GetCategoryReportAsync(ledger, 1, null, new HashSet<Guid>(), false, true));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Api.GetCategoryReportAsync(ledger, 1, null, new HashSet<Guid> { Guid.NewGuid() }, true, true));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Api.GetCategoryReportAsync(ledger, 1, null, new HashSet<Guid> { Guid.NewGuid(), Guid.NewGuid() }, false, true));
        Assert.Empty(f.Requests);
    }

    [Theory]
    [InlineData(Category + "," + Category, Total)]
    [InlineData("null", Total)]
    [InlineData("""{"categoryId":"00000000-0000-0000-0000-000000000000","months":""" + Months + ""","annual":null}""", Total)]
    [InlineData("""{"categoryId":"10000000-0000-4000-8000-000000000001","months":[],"annual":null}""", Total)]
    [InlineData(Category, "null")]
    [InlineData(Category, """{"months":[],"annual":null}""")]
    [InlineData(Category, """{"months":""" + Months + "}")]
    [InlineData(Category, """{"months":""" + Months + ""","annual":0}""")]
    [InlineData(Category, """{"months":""" + Months + ""","annual":null,"annual":null}""")]
    [InlineData(Category, """{"months":""" + Months + ""","annual":"9223372036854775808"}""")]
    public async Task MalformedCategoriesAreRejected(string rows, string total)
    {
        using var f = new Fixture(_ => Json(Categories(rows, total)));
        await Assert.ThrowsAsync<ApiConnectionException>(() =>
            f.Api.GetCategoryReportAsync(Guid.NewGuid(), 2026, null, new HashSet<Guid>(), false, false));
    }
}
