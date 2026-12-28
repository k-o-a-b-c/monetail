using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Balances;
using Monetail.Api.Features.Monetail.Receipts;
using Monetail.Api.Features.Monetail.Transfers;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    private async Task<string?> FindPeriodViolationAsync(IQueryable<DateTime> dates, DateOnly? from, DateOnly? to, CancellationToken token,
        IQueryable<DateOnly>? balanceDates = null)
    {
        if (from is DateOnly first && (await dates.AnyAsync(day => day < first.ToDateTime(TimeOnly.MinValue), token) ||
            balanceDates is not null && await balanceDates.AnyAsync(day => day < first, token)))
            return "validFrom";
        if (to is DateOnly last && (await dates.AnyAsync(day => day > last.ToDateTime(new TimeOnly(23, 59, 59)), token) ||
            balanceDates is not null && await balanceDates.AnyAsync(day => day > last, token)))
            return "validTo";
        return null;
    }

    private static LedgerApiFault ReferencePeriodConflict(string field) =>
        new(409, "period_conflict", "既存の記録が期間外になるため変更できません。", field);

    private Task<string?> FindCategoryPeriodViolationAsync(Guid ledger, Guid category, DateOnly? from, DateOnly? to, CancellationToken token)
    {
        var dates = from receiptGroup in context.Set<LedgerReceiptGroup>()
                    join receipt in context.Set<LedgerReceipt>() on new { receiptGroup.LedgerId, Id = receiptGroup.ReceiptId }
                        equals new { receipt.LedgerId, receipt.Id }
                    where receiptGroup.LedgerId == ledger && receiptGroup.CategoryId == category
                    select receipt.TransactionAt;
        return FindPeriodViolationAsync(dates, from, to, token);
    }

    private Task<string?> FindPaymentMethodPeriodViolationAsync(Guid ledger, Guid paymentMethod, DateOnly? from, DateOnly? to, CancellationToken token)
    {
        var receipts = context.Set<LedgerReceipt>()
            .Where(row => row.LedgerId == ledger && row.PaymentMethodId == paymentMethod)
            .Select(row => row.TransactionAt);
        var transfers = context.Set<LedgerTransfer>()
            .Where(row => row.LedgerId == ledger && (row.FromPaymentMethodId == paymentMethod || row.ToPaymentMethodId == paymentMethod))
            .Select(row => row.TransactionAt);
        var balanceDates = context.Set<LedgerBalance>()
            .Where(row => row.LedgerId == ledger && row.PaymentMethodId == paymentMethod)
            .Select(row => row.Date);
        return FindPeriodViolationAsync(receipts.Union(transfers), from, to, token, balanceDates);
    }

    private Task<string?> FindPersonPeriodViolationAsync(Guid ledger, Guid person, DateOnly? from, DateOnly? to, CancellationToken token)
    {
        var paying = from receipt in context.Set<LedgerReceipt>()
                     join payment in context.Set<LedgerPaymentMethod>() on new { receipt.LedgerId, Id = receipt.PaymentMethodId } equals new { payment.LedgerId, payment.Id }
                     where receipt.LedgerId == ledger && payment.OwnerPersonId == person
                     select receipt;
        var targeted = from target in context.Set<LedgerReceiptDetailPerson>()
                       join detail in context.Set<LedgerReceiptDetail>() on new { target.LedgerId, Id = target.DetailId } equals new { detail.LedgerId, detail.Id }
                       join receiptGroup in context.Set<LedgerReceiptGroup>() on new { detail.LedgerId, Id = detail.GroupId } equals new { receiptGroup.LedgerId, receiptGroup.Id }
                       join receipt in context.Set<LedgerReceipt>() on new { receiptGroup.LedgerId, Id = receiptGroup.ReceiptId } equals new { receipt.LedgerId, receipt.Id }
                       where target.LedgerId == ledger && target.PersonId == person
                       select receipt;
        var transferred = from transfer in context.Set<LedgerTransfer>()
                          join source in context.Set<LedgerPaymentMethod>() on new { transfer.LedgerId, Id = transfer.FromPaymentMethodId } equals new { source.LedgerId, source.Id }
                          join destination in context.Set<LedgerPaymentMethod>() on new { transfer.LedgerId, Id = transfer.ToPaymentMethodId } equals new { destination.LedgerId, destination.Id }
                          where transfer.LedgerId == ledger && (source.OwnerPersonId == person || destination.OwnerPersonId == person)
                          select transfer.TransactionAt;
        var balanceDates = from balance in context.Set<LedgerBalance>()
                           join payment in context.Set<LedgerPaymentMethod>() on new { balance.LedgerId, Id = balance.PaymentMethodId } equals new { payment.LedgerId, payment.Id }
                           where balance.LedgerId == ledger && payment.OwnerPersonId == person
                           select balance.Date;
        return FindPeriodViolationAsync(paying.Select(row => row.TransactionAt)
            .Union(targeted.Select(row => row.TransactionAt)).Union(transferred), from, to, token, balanceDates);
    }
}
