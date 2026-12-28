using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Monetail.Api.Tests;

public sealed partial class LedgerAccountStateTests
{
    [Fact]
    public async Task OrderWritesUseOnlyTheRelevantRevisionAndRenameStillChecksTheRowRevision()
    {
        await using var f = await RecordApiFixture.Create();
        var secondLedger = await CreateAsync(f.Client, "もう一つ");
        var root = $"/ledgers/{f.Ledger}";
        using var newPayment = await f.Client.PostBusinessAsync(root + "/payment-methods",
            new { requestId = Guid.NewGuid(), ownerPersonId = f.Owner, name = "カード" });
        Assert.Equal(HttpStatusCode.Created, newPayment.StatusCode);
        var paymentList = await newPayment.Content.ReadFromJsonAsync<JsonElement>();
        var newMethod = paymentList.GetProperty("paymentMethods").EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == "カード").GetProperty("paymentMethodId").GetGuid();
        var capture = new UpdateCapture();
        using var host = RecordApiTestData.HistoryHost(f, capture);
        using var client = f.App.Client(host);
        await f.App.LoginWithCsrfAsync(client);

        var ledgers = await ListAsync(client);
        capture.Clear();
        using var order = await SaveLedgerOrderAsync(client, ledgers.OrderRevision, [secondLedger.LedgerId, Guid.Parse(f.Ledger)]);
        Assert.Equal(HttpStatusCode.OK, order.StatusCode);
        // 本人別の順序版は同じ書込トランザクション内ですでに照合している。
        capture.Check("ledger_account_state", ["order_revision"], ["auth_user_id"]);
        capture.Check("ledger_members", ["display_order"], ["ledger_id", "auth_user_id"]);

        var people = await client.GetFromJsonAsync<JsonElement>(root + "/people");
        await SaveOrder("people", new { revision = people.GetProperty("orderRevision"), personIds = new[] { f.Other, f.Owner } });
        capture.Check("ledgers", ["people_order_revision"], ["id", "people_order_revision"]);
        capture.Check("ledger_people", ["display_order"], ["ledger_id", "id"]);

        var categories = await client.GetFromJsonAsync<JsonElement>(root + "/categories");
        await SaveOrder("categories", new { revision = categories.GetProperty("orderRevision"), categoryIds = new[] { f.OtherCategory, f.Category } });
        capture.Check("ledgers", ["category_order_revision"], ["id", "category_order_revision"]);
        capture.Check("ledger_categories", ["display_order"], ["ledger_id", "id"]);

        var ownerVersion = paymentList.GetProperty("ownerOrderRevisions").EnumerateArray()
            .Single(row => row.GetProperty("ownerPersonId").GetString() == f.Owner).GetProperty("orderRevision");
        await SaveOrder("payment-methods", new { revision = ownerVersion, ownerPersonId = f.Owner, paymentMethodIds = new[] { newMethod, Guid.Parse(f.Payment) } });
        capture.Check("ledger_people", ["payment_order_revision"], ["ledger_id", "id", "payment_order_revision"]);
        capture.Check("ledger_payment_methods", ["display_order"], ["ledger_id", "owner_person_id", "id"]);

        // 順序変更前に読んだ家計簿の行版で属性を変更でき、その版自体はSQL条件から外れない。
        var ledger = ledgers.Ledgers.Single(row => row.LedgerId == Guid.Parse(f.Ledger));
        capture.Clear();
        using var renamed = await RenameLedgerAsync(client, ledger.LedgerId, new { revision = ledger.Revision, name = "変更後" });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        capture.Check("ledgers", ["name", "revision"], ["id", "revision"]);

        async Task SaveOrder(string collection, object input)
        {
            capture.Clear();
            using var response = await client.PutBusinessAsync($"{root}/{collection}/order", input);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    private sealed class UpdateCapture : DbCommandInterceptor
    {
        private readonly List<string> commands = [];

        public void Clear() => commands.Clear();

        // WHEREのキーと版、SETの変更列だけを検証する。SQLの別名、引数名、条件の並びには依存しない。
        public void Check(string table, string[] set, string[] where)
        {
            var updates = commands.Where(sql => sql.StartsWith($"UPDATE \"{table}\"", StringComparison.Ordinal)).ToArray();
            Assert.NotEmpty(updates);
            foreach (var sql in updates)
            {
                var clauses = Regex.Split(sql, @"\b(?:SET|WHERE|RETURNING)\b");
                Assert.True(clauses.Length >= 3, sql);
                Assert.Equal(set.Order(), Columns(clauses[1]));
                Assert.Equal(where.Order(), Columns(clauses[2]));
            }
        }

        private static IEnumerable<string> Columns(string clause) =>
            Regex.Matches(clause, "\"([a-z_]+)\"\\s*=").Select(match => match.Groups[1].Value).Order();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData data,
            InterceptionResult<DbDataReader> result, CancellationToken token = default)
        {
            commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData data,
            InterceptionResult<int> result, CancellationToken token = default)
        {
            commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}

public sealed partial class CategoryApiTests
{
    [Fact]
    public async Task IgnoredSecondPositionUpdateRollsBackTheOrderRevisionAndTheFirstPosition()
    {
        await using var f = await Fixture.Create();
        var a = await f.Category("A");
        var b = await f.Category("B");
        // 2行目を更新しなかった場合も、親版と1行目だけを確定させない。
        f.App.Database.Execute("""
            CREATE TABLE test_position_writes(n INTEGER);
            CREATE TRIGGER ignore_second_position BEFORE UPDATE OF display_order ON ledger_categories
            BEGIN
                INSERT INTO test_position_writes VALUES(1);
                SELECT CASE WHEN (SELECT COUNT(*) FROM test_position_writes) = 2 THEN RAISE(IGNORE) END;
            END;
            """);
        var before = f.Snapshot();
        var error = await Order(f, [Id(b), Id(a)], status: 500);
        StoreProblemAssertions.AssertInternalError(error);
        Assert.Equal(before, f.Snapshot());
    }
}
