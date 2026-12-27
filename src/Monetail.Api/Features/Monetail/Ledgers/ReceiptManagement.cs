using Monetail.Domain.Ledgers;
using Monetail.Domain.Receipts;
using SharedReceiptValidation = Monetail.Domain.Receipts.ReceiptValidation;
using ParsedReceipt = Monetail.Domain.Receipts.ParsedReceipt;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Operations;
using Monetail.Api.Features.Monetail.Receipts;
using Monetail.Api.Features.Monetail.Taxes;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    private static Guid ReceiptId() => Guid.CreateVersion7();
    private static string D(Guid id) => id.ToString("D");

    public Task<object> GetReceiptAsync(Guid ledger, Guid id, IQueryCollection query, CurrentSession actor, CancellationToken token) =>
        ReadInLedgerAsync(ledger, actor, _ => true, async _ =>
        {
            LedgerPayload.RequireEmptyQuery(query);
            return await ReceiptInfoAsync(await ReceiptGraphAsync(await ReceiptRootAsync(ledger, id, token), token), token);
        }, token);

    internal Task<object> WriteReceiptAsync(Guid ledger, Guid? id, JsonElement json, BusinessRequestId requestKey, CurrentSession actor, CancellationToken token)
    {
        return InLedgerAsync(ledger, actor, CanWriteRecords, async member =>
        {
            var input = ReceiptPayload.Decode(json, id is not null, requestKey);
            var operation = id is null ? "receipt.create" : "receipt.update";
            string?[] hashParts = [ledger.ToString("N"), id?.ToString("N"), input.Revision?.ToString("N"), input.Canonical()];
            // 通常登録は既存の成功記録と同じ入力で照合する。
            var hash = OperationRequest.Hash(input.IsProvisional ? [.. hashParts, "isProvisional:true"] : hashParts);
            var replay = await PreviousAsync(input.RequestId, operation, hash, actor, token);
            // 成功の再送は現在の認証・参加・書込ロールを確認し、業務処理/版照合を繰り返さない。
            if (replay is not null) return new ReceiptWriteResult(id is null ? 201 : 204, replay.ResultId);
            var root = id is null ? null : await ReceiptRootAsync(ledger, id.Value, token);
            var payments = await RecordPaymentsAsync(ledger, token, root?.PaymentMethodId ?? input.PaymentMethodId, input.PaymentMethodId);
            if (root is not null)
                RequireRecordPayment(payments, root.PaymentMethodId, member);
            var payment = RequireRecordPayment(payments, input.PaymentMethodId, member, "paymentMethodId");
            input.ValidateSavedText();
            var calculation = input.ToCalculationInput();
            ParsedReceipt parsed;
            try
            {
                parsed = SharedReceiptValidation.Parse(calculation);
            }
            catch (ReceiptValidationException error)
            {
                throw LedgerPayload.Bad(error.Message, error.Field);
            }
            if (root is not null && root.Revision != input.Revision)
                throw Conflict();
            var old = root is null ? null : await ReceiptGraphAsync(root, token);
            var amounts = await ValidateReceiptMastersAsync(ledger, input, old, parsed, payment, token);
            ValidateReceiptIds(input, old);
            var inclusion = parsed.TaxInclusionMode;
            var rounding = parsed.TaxRoundingMode;
            var recurrence = calculation.RecurrenceUnit;
            var key = id ?? ReceiptId();
            var changed = old is null || !ReceiptUnchanged(input, parsed, old, inclusion, rounding, recurrence);
            if (old is null)
            {
                var createdAt = Now;
                context.Add(new LedgerReceipt
                {
                    LedgerId = ledger, Id = key, TransactionAt = parsed.TransactionAt, ShopName = input.ShopName,
                    ShopLocation = input.ShopLocation, PaymentMethodId = input.PaymentMethodId,
                    TaxInclusionMode = inclusion, TaxRoundingMode = rounding,
                    RecurrenceInterval = (int?)input.RecurrenceInterval, RecurrenceUnit = recurrence,
                    TotalAmount = amounts.TotalAmount, IsProvisional = input.IsProvisional, Memo = input.Memo, Revision = Version(),
                    CreatedByAuthUserId = actor.AuthUserId, UpdatedByAuthUserId = actor.AuthUserId,
                    CreatedAtUtc = createdAt, UpdatedAtUtc = createdAt
                });
                await context.SaveChangesAsync(token);
            }
            else if (changed)
            {
                var now = Now;
                var revision = Version();
                var count = await context.Set<LedgerReceipt>().Where(row => row.LedgerId == ledger && row.Id == key && row.Revision == input.Revision)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.TransactionAt, parsed.TransactionAt)
                        .SetProperty(row => row.ShopName, input.ShopName).SetProperty(row => row.ShopLocation, input.ShopLocation)
                        .SetProperty(row => row.PaymentMethodId, input.PaymentMethodId).SetProperty(row => row.TaxInclusionMode, inclusion)
                        .SetProperty(row => row.TaxRoundingMode, rounding).SetProperty(row => row.RecurrenceInterval, (int?)input.RecurrenceInterval)
                        .SetProperty(row => row.RecurrenceUnit, recurrence).SetProperty(row => row.Memo, input.Memo)
                        .SetProperty(row => row.IsProvisional, input.IsProvisional)
                        .SetProperty(row => row.TotalAmount, amounts.TotalAmount).SetProperty(row => row.Revision, revision)
                        .SetProperty(row => row.UpdatedByAuthUserId, actor.AuthUserId).SetProperty(row => row.UpdatedAtUtc, now), token);
                if (count != 1)
                    throw await context.Set<LedgerReceipt>().AnyAsync(row => row.LedgerId == ledger && row.Id == key, token) ? Conflict() : Missing();
            }
            if (changed) await SaveReceiptChildrenAsync(ledger, key, input, parsed, old, token);
            if (!changed)
            {
                // 親をUPDATEせず、版一致を条件に成功記録だけを原子的にINSERTする。
                var count = await context.Database.ExecuteSqlAsync($"""
                    INSERT INTO operation_requests(request_id,operation_type,actor_auth_user_id,request_hash,result_id,created_at_utc)
                    SELECT {input.RequestId},{operation},{actor.AuthUserId},{hash},{key},{Now}
                    WHERE EXISTS(SELECT 1 FROM ledger_receipts WHERE ledger_id={ledger} AND id={key} AND revision={input.Revision})
                    """, token);
                if (count != 1)
                    throw await context.Set<LedgerReceipt>().AnyAsync(row => row.LedgerId == ledger && row.Id == key, token) ? Conflict() : Missing();
            }
            else
            {
                Record(input.RequestId, operation, hash, key, actor);
                await context.SaveChangesAsync(token);
            }
            return new ReceiptWriteResult(id is null ? 201 : 204, key);
        }, token);
    }

    public Task<object> DeleteReceiptAsync(Guid ledger, Guid id, Guid request, Guid revision, CurrentSession actor, CancellationToken token)
    {
        return InLedgerAsync(ledger, actor, CanWriteRecords, async member =>
        {
            var hash = OperationRequest.Hash(ledger.ToString("N"), id.ToString("N"), revision.ToString("N"));
            if (await PreviousAsync(request, "receipt.delete", hash, actor, token) is not null) return new ReceiptWriteResult(204, id);
            var root = await ReceiptRootAsync(ledger, id, token);
            var payments = await RecordPaymentsAsync(ledger, token, root.PaymentMethodId);
            RequireRecordPayment(payments, root.PaymentMethodId, member);
            if (root.Revision != revision) throw Conflict();
            var graph = await ReceiptGraphAsync(root, token);
            var details = graph.Details.Select(row => row.Id).ToArray(); var groups = graph.Groups.Select(row => row.Id).ToArray();
            await context.Set<LedgerReceiptDetailPerson>().Where(row => row.LedgerId == ledger && details.Contains(row.DetailId)).ExecuteDeleteAsync(token);
            await context.Set<LedgerReceiptDetail>().Where(row => row.LedgerId == ledger && groups.Contains(row.GroupId)).ExecuteDeleteAsync(token);
            await context.Set<LedgerReceiptGroup>().Where(row => row.LedgerId == ledger && row.ReceiptId == id).ExecuteDeleteAsync(token);
            var count = await context.Set<LedgerReceipt>().Where(row => row.LedgerId == ledger && row.Id == id && row.Revision == revision).ExecuteDeleteAsync(token);
            if (count != 1) throw Conflict();
            Record(request, "receipt.delete", hash, id, actor);
            await context.SaveChangesAsync(token);
            return new ReceiptWriteResult(204, id);
        }, token);
    }

    private static LedgerApiFault MissingInputReference(string field) => LedgerPayload.Bad("この家計簿のマスタを指定してください。", field);

    private Task<Dictionary<Guid, LedgerPaymentMethod>> RecordPaymentsAsync(Guid ledger, CancellationToken token, params Guid[] ids) =>
        context.Set<LedgerPaymentMethod>().AsNoTracking().Where(row => row.LedgerId == ledger && ids.Contains(row.Id))
            .ToDictionaryAsync(row => row.Id, token);

    private static LedgerPaymentMethod RequireRecordPayment(Dictionary<Guid, LedgerPaymentMethod> payments, Guid id, LedgerMember member,
        string? inputField = null)
    {
        if (!payments.TryGetValue(id, out var payment))
            throw inputField is null ? Missing() : MissingInputReference(inputField);
        if (!LedgerWriteRules.CanWriteForPaymentOwner(member.Role, member.PersonId, payment.OwnerPersonId))
            throw Forbidden();
        return payment;
    }

    private async Task<LedgerReceipt> ReceiptRootAsync(Guid ledger, Guid id, CancellationToken token) =>
        await context.Set<LedgerReceipt>().AsNoTracking().SingleOrDefaultAsync(row => row.LedgerId == ledger && row.Id == id, token) ?? throw Missing();

    private async Task<ReceiptGraph> ReceiptGraphAsync(LedgerReceipt root, CancellationToken token)
    {
        var ledger = root.LedgerId;
        var id = root.Id;
        var groups = await context.Set<LedgerReceiptGroup>().AsNoTracking().Where(row => row.LedgerId == ledger && row.ReceiptId == id).ToArrayAsync(token);
        var groupIds = groups.Select(row => row.Id).ToArray();
        var details = await context.Set<LedgerReceiptDetail>().AsNoTracking().Where(row => row.LedgerId == ledger && groupIds.Contains(row.GroupId)).ToArrayAsync(token);
        var detailIds = details.Select(row => row.Id).ToArray();
        var people = await context.Set<LedgerReceiptDetailPerson>().AsNoTracking().Where(row => row.LedgerId == ledger && detailIds.Contains(row.DetailId)).ToArrayAsync(token);
        return new(root, groups, details, people);
    }

    private async Task<object> ReceiptInfoAsync(ReceiptGraph graph, CancellationToken token)
    {
        var ledger = graph.Root.LedgerId;
        var categories = await context.Set<LedgerCategory>().AsNoTracking().Where(row => row.LedgerId == ledger).ToDictionaryAsync(row => row.Id, token);
        var people = await context.Set<LedgerPerson>().AsNoTracking().Where(row => row.LedgerId == ledger).ToDictionaryAsync(row => row.Id, token);
        var r = graph.Root;
        return new
        {
            receiptId = D(r.Id), transactionAt = r.TransactionAt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
            shopName = r.ShopName, shopLocation = r.ShopLocation, paymentMethodId = D(r.PaymentMethodId), taxInclusionMode = PublicTaxInclusion(r.TaxInclusionMode),
            taxRoundingMode = PublicTaxRounding(r.TaxRoundingMode), recurrenceInterval = r.RecurrenceInterval, recurrenceUnit = r.RecurrenceUnit?.ToString(),
            isProvisional = r.IsProvisional, memo = ReceiptPayload.NormalizeMemo(r.Memo), revision = D(r.Revision), groups = graph.Groups.OrderBy(g => categories[g.CategoryId].DisplayOrder).ThenBy(g => g.CategoryId).Select(g => new
            {
                groupId = D(g.Id), categoryId = D(g.CategoryId), memo = ReceiptPayload.NormalizeMemo(g.Memo),
                details = graph.Details.Where(d => d.GroupId == g.Id).OrderBy(d => d.DisplayOrder).ThenBy(d => d.Id).Select(d => new
                {
                    detailId = D(d.Id), displayOrder = d.DisplayOrder, name = d.Name, unitPrice = d.UnitPrice, quantity = d.Quantity, discountAmount = d.DiscountAmount,
                    discountRate = Number(d.DiscountRate), taxRate = d.TaxRate is decimal rate ? Number(rate) : null,
                    expenseType = d.ExpenseType.ToString(), occurrenceType = d.OccurrenceType.ToString(), memo = ReceiptPayload.NormalizeMemo(d.Memo),
                    personIds = graph.People.Where(p => p.DetailId == d.Id).OrderBy(p => people[p.PersonId].DisplayOrder).ThenBy(p => p.PersonId).Select(p => D(p.PersonId)).ToArray()
                }).ToArray()
            }).ToArray()
        };
    }
    private static int PublicTaxInclusion(TaxInclusionMode mode) => mode == TaxInclusionMode.Inclusive ? 0 : 1;
    private static string PublicTaxRounding(TaxRoundingMode mode) => mode == TaxRoundingMode.Floor ? "floor" : "half_up";
    private static string Number(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);
    private sealed record ReceiptGraph(LedgerReceipt Root, LedgerReceiptGroup[] Groups, LedgerReceiptDetail[] Details, LedgerReceiptDetailPerson[] People);
}
