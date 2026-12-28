using System.Globalization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Balances;
using Monetail.Authentication;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> ListBalancesAsync(Guid ledger, IQueryCollection query, IDataProtectionProvider protection,
        CurrentSession actor, CancellationToken token) => ReadInLedgerAsync(ledger, actor, _ => true, async _ =>
    {
        var filter = BalanceListQuery.Read(query);
        var position = filter.Position(ledger, protection);
        var rows = context.Set<LedgerBalance>().AsNoTracking().Where(b => b.LedgerId == ledger);
        if (filter.Payment is { } payment)
            rows = rows.Where(b => b.PaymentMethodId == payment);
        if (filter.Owner is { } owner)
            rows = rows.Where(b => context.Set<LedgerPaymentMethod>().Any(p =>
                p.LedgerId == ledger && p.Id == b.PaymentMethodId && p.OwnerPersonId == owner));

        string? next = null;
        if (filter.From is { } from && filter.To is { } to)
        {
            rows = rows.Where(b => b.Date >= from && b.Date <= to);
        }
        else
        {
            if (position is { } before)
                rows = rows.Where(b => b.Date < before);

            // 対象日の選定・後続の有無・行の読取は参加確認と同じスナップショット内。
            var dates = await rows.Select(b => b.Date).Distinct().OrderByDescending(d => d).Take(101).ToArrayAsync(token);
            if (dates.Length > 100)
            {
                var lastDay = dates[99];
                rows = rows.Where(b => b.Date >= lastDay);
                next = filter.Next(ledger, protection, lastDay);
            }
        }

        var page = await rows.OrderByDescending(b => b.Date).ThenByDescending(b => b.Id)
            .Select(b => new { b.Id, b.Date, b.PaymentMethodId, b.Balance, b.ValuationAmount, b.Memo, b.Revision })
            .ToArrayAsync(token);
        return new
        {
            balances = page.Select(b => new
            {
                balanceId = D(b.Id), date = b.Date, paymentMethodId = D(b.PaymentMethodId),
                balance = b.Balance?.ToString(CultureInfo.InvariantCulture),
                valuationAmount = b.ValuationAmount?.ToString(CultureInfo.InvariantCulture),
                memo = b.Memo, revision = D(b.Revision)
            }).ToArray(),
            nextCursor = next
        };
    }, token);
}
