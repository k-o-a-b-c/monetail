using System.Net;
using System.Text;
using Monetail.Windows.Authentication;
using Xunit;
using Fixture = Monetail.Windows.Client.Tests.ReceiptsClientTests.Fixture;

namespace Monetail.Windows.Client.Tests;

public sealed class CashFlowClientTests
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
}
