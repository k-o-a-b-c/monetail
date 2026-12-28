using System.Net;
using System.Text;
using Monetail.Domain.Ledgers;
using Monetail.Domain.Masters;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class LedgerClientTests
{
    public static TheoryData<string, int> ManagementWriteBoundaryCases()
    {
        var cases = new TheoryData<string, int>();
        foreach (var operation in new[] { "ledger.create", "ledger.rename", "ledger.order",
            "person.create", "person.update", "person.order", "category.create", "category.update", "category.order",
            "payment.create", "payment.update", "payment.order", "member.update", "invitation.issue" })
        {
            cases.Add(operation, 413);
            cases.Add(operation, 415);
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(ManagementWriteBoundaryCases))]
    public async Task ManagementWriteAcceptsAnHttpBoundaryRefusalWithoutAProblem(string operation, int status)
    {
        using var f = new Fixture(request =>
        {
            Assert.NotNull(request.Content);
            Assert.Empty(request.Content.Headers.ContentEncoding);
            var response = new HttpResponseMessage((HttpStatusCode)status);
            if (status == 415)
                response.Content = new StringContent("<html>format</html>", Encoding.UTF8, "text/html");
            return response;
        });
        var ledger = First.LedgerId;
        var id = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var person = new PersonInput("人物", null, null);
        var category = new CategoryInput("科目", IncomeExpenseKind.Expense, "ReducedFood");
        var payment = new PaymentMethodInput("支払方法");
        Task Write() => operation switch
        {
            "ledger.create" => f.Api.CreateLedgerAsync(new("家計簿")),
            "ledger.rename" => f.Api.RenameLedgerAsync(First with { Role = LedgerRole.Admin }, "新名称"),
            "ledger.order" => f.Api.SaveLedgerOrderAsync(revision, [ledger]),
            "person.create" => f.Api.CreatePersonAsync(ledger, new(person)),
            "person.update" => f.Api.UpdatePersonAsync(ledger, new(id, "旧", null, null, revision), person, true),
            "person.order" => f.Api.SavePeopleOrderAsync(ledger, revision, [id]),
            "category.create" => f.Api.CreateCategoryAsync(ledger, new(category)),
            "category.update" => f.Api.UpdateCategoryAsync(ledger, new(id, "旧", category.IncomeExpense, category.TaxCategoryCode, null, null, revision), new(name: "新")),
            "category.order" => f.Api.SaveCategoryOrderAsync(ledger, revision, [id]),
            "payment.create" => f.Api.CreatePaymentMethodAsync(ledger, new(id, payment)),
            "payment.update" => f.Api.UpdatePaymentMethodAsync(ledger, new(id, id, "旧", null, null, revision), new(name: "新")),
            "payment.order" => f.Api.SavePaymentMethodOrderAsync(ledger, id, revision, []),
            "member.update" => f.Api.UpdateMemberAsync(ledger, new(id, "参加者", LedgerRole.Viewer, null, revision), LedgerRole.Editor, null, Guid.NewGuid()),
            "invitation.issue" => f.Api.CreateInvitationAsync(ledger, new()),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        var error = await Record.ExceptionAsync(Write);
        var actual = operation.Split('.')[0] switch
        {
            "ledger" => Assert.IsType<LedgerRequestException>(error).StatusCode,
            "person" => Assert.IsType<PeopleRequestException>(error).StatusCode,
            "category" => Assert.IsType<CategoryRequestException>(error).StatusCode,
            "payment" => Assert.IsType<PaymentMethodRequestException>(error).StatusCode,
            _ => Assert.IsType<ParticipantRequestException>(error).StatusCode
        };
        Assert.Equal((HttpStatusCode)status, actual);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("ledgers")]
    [InlineData("people")]
    [InlineData("categories")]
    [InlineData("payments")]
    public async Task OversizedOrderDoesNotSendEvenAProactiveTokenRefresh(string list)
    {
        using var f = new Fixture(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        f.Store.Current = new("expired", "refresh", DateTimeOffset.UtcNow.AddMinutes(-1));
        var ids = Enumerable.Range(0, 1700).Select(_ => Guid.NewGuid()).ToArray();
        Task Write() => list switch
        {
            "ledgers" => f.Api.SaveLedgerOrderAsync(OrderRevision, ids),
            "people" => f.Api.SavePeopleOrderAsync(First.LedgerId, OrderRevision, ids),
            "categories" => f.Api.SaveCategoryOrderAsync(First.LedgerId, OrderRevision, ids),
            _ => f.Api.SavePaymentMethodOrderAsync(First.LedgerId, Second.LedgerId, OrderRevision, ids)
        };
        var error = await Record.ExceptionAsync(Write);
        var status = list switch
        {
            "ledgers" => Assert.IsType<LedgerRequestException>(error).StatusCode,
            "people" => Assert.IsType<PeopleRequestException>(error).StatusCode,
            "categories" => Assert.IsType<CategoryRequestException>(error).StatusCode,
            _ => Assert.IsType<PaymentMethodRequestException>(error).StatusCode
        };
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status);
        Assert.Empty(f.Requests);
        Assert.Equal("refresh", f.Store.Current!.RefreshToken);
    }

    [Theory]
    [InlineData(413, "empty-json")]
    [InlineData(413, "duplicate")]
    [InlineData(415, "broken-json")]
    [InlineData(415, "wrong-status")]
    public async Task MalformedBoundaryResponseDoesNotConfirmTheWrite(int status, string defect)
    {
        using var f = new Fixture(_ => defect == "wrong-status" ? RecordRevisionResponse.Create(status) :
            new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(defect switch
                {
                    "empty-json" => "",
                    "duplicate" => """{"extra":{"n":1,"n":2}}""",
                    _ => "{"
                }, Encoding.UTF8, "application/json")
            });
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.CreatePersonAsync(First.LedgerId, new(new("人物", null, null))));
        Assert.Single(f.Requests);
    }
}
