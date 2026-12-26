using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Records;

namespace Monetail.Windows.Presentation.Transfers;

public sealed partial class TransferEditorViewModel
{
    public static async Task<TransferEditorViewModel?> OpenAsync(RecordEditorContext context, Guid? id, CancellationToken token)
    {
        var ledger = context.LedgerId;
        var saved = id is Guid value ? await context.Api.GetTransferAsync(ledger, value, token) : null;
        var (people, methods) = await LoadEditorMastersAsync(context.Api, ledger, saved, token);
        token.ThrowIfCancellationRequested();
        var permissions = context.Api.LedgerPermissions(ledger);
        if (saved is null && !TransferEditorRules.CanCreate(permissions))
            return null;
        var editor = saved is null ? TransferEditorState.Create(DateOnly.FromDateTime(DateTime.Now)) : TransferEditorState.Edit(saved);
        if (saved is not null && !TransferEditorRules.CanEdit(permissions, methods, saved.FromPaymentMethodId, saved.ToPaymentMethodId))
            editor.EnterReadOnly(TransferReadOnlyReason.Forbidden);
        var model = new TransferEditorViewModel(editor, static () => new(false, false, false, false, true),
            paymentId => context.Api.PaymentName(ledger, paymentId),
            (query, ct) => context.Api.GetTransferSuggestionsAsync(ledger, query, ct),
            (query, ct) => context.Api.GetTransferAutofillAsync(ledger, query, ct))
        {
            Context = context
        };
        model.UpdateMasters(people, methods);
        return model;
    }

    // 詳細に現れた参照先がキャッシュにない場合だけ最新マスタを照合する。
    private static async Task<(PeopleInfo People, PaymentMethodsInfo Payments)> LoadEditorMastersAsync(
        MonetailApiClient api, Guid ledger, TransferInfo? saved, CancellationToken token)
    {
        var current = await api.LoadTransferMastersAsync(ledger, token);
        if (saved is null)
            return current;
        bool HasReference(Guid id) => current.Payments.PaymentMethods.FirstOrDefault(p => p.PaymentMethodId == id) is { } payment &&
            current.People.People.Any(p => p.PersonId == payment.OwnerPersonId);
        bool NeedsRefresh() => TransferEditorRules.CanCreate(api.LedgerPermissions(ledger)) &&
            (!HasReference(saved.FromPaymentMethodId) || !HasReference(saved.ToPaymentMethodId));
        if (NeedsRefresh())
        {
            token.ThrowIfCancellationRequested();
            current = await api.RefreshTransferMastersAsync(ledger, token);
            if (NeedsRefresh())
                throw new ApiConnectionException();
        }
        return current;
    }
}
