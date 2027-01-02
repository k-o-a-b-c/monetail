using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Balances;
using Monetail.Api.Features.Monetail.Receipts;
using Monetail.Authentication;
using Monetail.Domain.Balances;
using Monetail.Domain.Masters;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> InspectReceiptsAsync(Guid ledger, IQueryCollection query, IDataProtectionProvider protection,
        CurrentSession actor, CancellationToken token) => ReadInLedgerAsync(ledger, actor, _ => true, async _ =>
    {
        var protector = protection.CreateProtector($"Monetail.ReceiptInspection.Cursor.v1:{ledger:N}");
        var position = ReadInspectionPosition(query, protector);
        var parameters = new List<object> { new SqliteParameter("@ledger", ledger) };
        const string unassigned = """
            EXISTS (SELECT 1 FROM ledger_receipt_groups g
                WHERE g.ledger_id=r.ledger_id AND g.receipt_id=r.id
                  AND EXISTS (SELECT 1 FROM ledger_receipt_details d
                    WHERE d.ledger_id=g.ledger_id AND d.group_id=g.id
                      AND NOT EXISTS (SELECT 1 FROM ledger_receipt_detail_people t
                        WHERE t.ledger_id=d.ledger_id AND t.detail_id=d.id)))
            """;
        var sql = $"""
            SELECT r.id AS ReceiptId, r.transaction_at AS TransactionAt, r.shop_name AS ShopName,
                   r.shop_location AS ShopLocation, r.payment_method_id AS PaymentMethodId,
                   r.total_amount AS TotalAmount, r.memo AS Memo, r.is_provisional AS IsProvisional,
                   p.name AS PaymentMethodName, o.id AS OwnerPersonId, o.name AS OwnerName,
                   {unassigned} AS HasUnassignedDetail
            FROM ledger_receipts r
            JOIN ledger_payment_methods p ON p.ledger_id=r.ledger_id AND p.id=r.payment_method_id
            JOIN ledger_people o ON o.ledger_id=p.ledger_id AND o.id=p.owner_person_id
            WHERE r.ledger_id=@ledger AND (r.is_provisional=1 OR {unassigned})
            """;
        if (position is not null)
        {
            sql += "\nAND (r.transaction_at, r.id COLLATE BINARY)<(@at,@id)";
            parameters.Add(new SqliteParameter("@at", position.At));
            parameters.Add(new SqliteParameter("@id", position.Id));
        }
        sql += "\nORDER BY r.transaction_at DESC, r.id COLLATE BINARY DESC LIMIT 101";
        var entries = await context.Database.SqlQueryRaw<ReceiptInspectionEntry>(sql, parameters.ToArray()).ToArrayAsync(token);
        var rows = entries.Take(100).Select(row => new
        {
            receiptId = D(row.ReceiptId), transactionAt = row.TransactionAt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
            row.ShopName, shopLocation = ReceiptPayload.EmptyAsNull(row.ShopLocation), paymentMethodId = D(row.PaymentMethodId),
            row.TotalAmount, memo = ReceiptPayload.EmptyAsNull(row.Memo), row.IsProvisional,
            ownerPersonId = D(row.OwnerPersonId), row.OwnerName, row.PaymentMethodName, row.HasUnassignedDetail
        }).ToArray();
        return new
        {
            rows, nextCursor = entries.Length > 100
                ? protector.Protect(JsonSerializer.Serialize(new InspectionPosition(entries[99].TransactionAt, entries[99].ReceiptId)))
                : null
        };
    }, token);

    public Task<object> InspectBalancesAsync(Guid ledger, IQueryCollection query, IDataProtectionProvider protection,
        CurrentSession actor, CancellationToken token) => ReadInLedgerAsync(ledger, actor, _ => true, async _ =>
    {
        var protector = protection.CreateProtector($"Monetail.BalanceInspection.Cursor.v1:{ledger:N}");
        var position = ReadInspectionPosition(query, protector);
        var end = position is null ? DateOnly.MaxValue : DateOnly.FromDateTime(position.At);
        var recorded = context.Set<LedgerBalance>().AsNoTracking()
            .Where(b => b.LedgerId == ledger && b.Date <= end && b.Balance != null);
        var last = await recorded.Select(b => (DateOnly?)b.Date).MaxAsync(token);
        if (last is null)
            return new { rows = Array.Empty<object>(), nextCursor = (string?)null };
        var methods = await (from p in context.Set<LedgerPaymentMethod>().AsNoTracking()
                             join o in context.Set<LedgerPerson>().AsNoTracking()
                                 on new { p.LedgerId, Id = p.OwnerPersonId } equals new { o.LedgerId, o.Id }
                             where p.LedgerId == ledger && recorded.Any(b => b.PaymentMethodId == p.Id)
                             select new { p.Id, p.Name, OwnerId = o.Id, OwnerName = o.Name,
                                 p.ValidFrom, p.ValidTo, OwnerFrom = o.ValidFrom, OwnerTo = o.ValidTo }).ToDictionaryAsync(p => p.Id, token);
        var estimates = new Dictionary<Guid, BalanceEstimateCalculator>();
        // 同一支払方法の記録を日末で基準に戻す直前に比較する。評価額だけの登録はイベントにしない。
        // 差異が疎でも、先頭から連続走査して表示行の末尾101件だけを保持する。
        Queue<(InspectionPosition Position, object Row)> page = new(101);
        await foreach (var entry in ReportEstimateEntries(ledger, DateOnly.MinValue, last.Value, methods.Keys)
            .AsAsyncEnumerable().WithCancellation(token))
        {
            if (entry.Subtract is bool subtract)
            {
                estimates[entry.PaymentMethodId].Apply(checked((int)entry.Amount!.Value), subtract);
                continue;
            }
            if (entry.At is DateTime at && entry.Id is Guid id &&
                entry.Amount is long balance && estimates[entry.PaymentMethodId].Amount is long estimated &&
                balance != estimated)
            {
                var date = DateOnly.FromDateTime(at);
                var day = date.ToDateTime(TimeOnly.MinValue);
                var p = methods[entry.PaymentMethodId];
                if ((position is null || day < position.At || (day == position.At && id.CompareTo(position.Id) < 0)) &&
                    PaymentMethodAvailability.IsActiveOn(date, (p.ValidFrom, p.ValidTo), (p.OwnerFrom, p.OwnerTo)))
                {
                    if (page.Count == 101)
                        page.Dequeue();
                    page.Enqueue((new(day, id), new
                    {
                        date, paymentMethodId = D(p.Id), ownerPersonId = D(p.OwnerId), p.OwnerName, paymentMethodName = p.Name,
                        balance = balance.ToString(CultureInfo.InvariantCulture), estimatedBalance = estimated.ToString(CultureInfo.InvariantCulture)
                    }));
                }
            }
            estimates[entry.PaymentMethodId] = new(entry.Amount);
        }
        var rows = page.Reverse().Take(100).ToArray();
        return new
        {
            rows = rows.Select(r => r.Row).ToArray(),
            nextCursor = page.Count > 100 ? protector.Protect(JsonSerializer.Serialize(rows[^1].Position)) : null
        };
    }, token);

    private static InspectionPosition? ReadInspectionPosition(IQueryCollection query, IDataProtector protector)
    {
        foreach (var pair in query)
            if (!pair.Key.Equals("cursor", StringComparison.OrdinalIgnoreCase) || pair.Value.Count != 1)
                throw LedgerPayload.Bad("検索項目を確認してください。", pair.Key);
        if (!query.TryGetValue("cursor", out var cursor))
            return null;
        try
        {
            var position = JsonSerializer.Deserialize<InspectionPosition>(protector.Unprotect(cursor.ToString()));
            if (position is not null && position.Id != Guid.Empty)
                return position;
        }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException or ArgumentException)
        {
            // 機能・家計簿の不一致と破損を区別しない。
        }
        throw new LedgerApiFault(400, "invalid_cursor", "続きの取得位置を確認できません。検索条件を指定し直してください。", "cursor");
    }

    private sealed record InspectionPosition(DateTime At, Guid Id);

    private sealed class ReceiptInspectionEntry
    {
        public Guid ReceiptId { get; set; }
        public DateTime TransactionAt { get; set; }
        public string ShopName { get; set; } = null!;
        public string? ShopLocation { get; set; }
        public Guid PaymentMethodId { get; set; }
        public int TotalAmount { get; set; }
        public string? Memo { get; set; }
        public bool IsProvisional { get; set; }
        public Guid OwnerPersonId { get; set; }
        public string OwnerName { get; set; } = null!;
        public string PaymentMethodName { get; set; } = null!;
        public bool HasUnassignedDetail { get; set; }
    }
}
