using Monetail.Windows.Client.Ledgers;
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
        var people = await context.Masters.GetPeopleAsync(ledger, ct => context.Api.ListPeopleAsync(ledger, ct), token);
        var methods = await context.Masters.GetPaymentsAsync(ledger, ct => context.Api.ListPaymentMethodsAsync(ledger, ct), token);
        token.ThrowIfCancellationRequested();
        if (saved is null && !TransferEditorRules.CanCreate(methods))
            return null;
        var editor = saved is null ? TransferEditorState.Create(DateOnly.FromDateTime(DateTime.Now)) : TransferEditorState.Edit(saved);
        if (saved is not null && (!TransferEditorRules.CanUse(methods, saved.FromPaymentMethodId) || !TransferEditorRules.CanUse(methods, saved.ToPaymentMethodId)))
            editor.EnterReadOnly(TransferReadOnlyReason.Forbidden);
        var model = new TransferEditorViewModel(editor, static () => new(false, false, false, false, true),
            paymentId => context.Masters.PaymentName(ledger, paymentId),
            (query, ct) => context.Api.GetTransferSuggestionsAsync(ledger, query, ct),
            (query, ct) => context.Api.GetTransferAutofillAsync(ledger, query, ct))
        {
            Context = context
        };
        model.UpdateMasters(people, methods);
        return model;
    }
}
