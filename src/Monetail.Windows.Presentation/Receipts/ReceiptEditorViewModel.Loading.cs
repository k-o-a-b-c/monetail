using Monetail.Domain.Receipts;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Presentation.Records;

namespace Monetail.Windows.Presentation.Receipts;

public sealed partial class ReceiptEditorViewModel
{
    // 未確定の日時欄はHeaderの最後の有効値で代用しない。生文字列はViewのまま保持する。
    public DateOnly? ConfirmedDate
    {
        get; private set;
    }
    // 認証待ち等による一時的な入力禁止とは区別し、閲覧として開いた保存値は再検証しない。
    private bool viewingSavedReceipt;
    public static Task<ReceiptEditorViewModel> OpenAsync(RecordEditorContext context, Guid? id, CancellationToken token) =>
        OpenAsync(context, id, token, null);

    private static async Task<ReceiptEditorViewModel> OpenAsync(RecordEditorContext context, Guid? id, CancellationToken token,
        Action<System.Net.HttpStatusCode>? onDenial)
    {
        var initial = new ReceiptHeaderDraft
        {
            TransactionAt = DateTime.Today,
            ShopLocation = "",
            Memo = null,
            TaxInclusionMode = TaxInclusionMode.Inclusive,
            TaxRoundingMode = TaxRoundingMode.Floor
        };
        var ledger = context.LedgerId;
        var info = id is not Guid receiptId ? null : onDenial is null
            ? await context.Api.GetReceiptAsync(ledger, receiptId, token)
            : await context.Api.ReloadReceiptAsync(ledger, receiptId, token, onDenial);
        var taxes = await context.Api.LoadReceiptMastersAsync(ledger, token);
        // 最新レシートだけが先に新しい支払方法を参照することがある。欠落を所有権喪失と判定しない。
        bool NeedsOwner() => info is not null && context.Api.LedgerPermissions(ledger) is { CurrentRole: LedgerRole.Editor, MyPersonId: not null } &&
            !(context.Api.CachedPayments(ledger)?.PaymentMethods.FirstOrDefault(p => p.PaymentMethodId == info.PaymentMethodId) is { } payment &&
                context.Api.CachedPeople(ledger)?.People.Any(p => p.PersonId == payment.OwnerPersonId) == true);
        if (NeedsOwner())
        {
            await context.Api.ListPeopleAsync(ledger, token);
            token.ThrowIfCancellationRequested();
            await context.Api.ListPaymentMethodsAsync(ledger, token);
            if (NeedsOwner())
                throw new ApiConnectionException();
        }
        token.ThrowIfCancellationRequested();
        ReceiptEditorViewModel? model = null;
        ReceiptCategoryDefaults Defaults(Guid category, DateTime? date)
        {
            var categories = context.Api.CachedCategories(ledger)
                ?? throw new ReceiptInputException("categoryId", "科目情報を取得できませんでした。");
            var master = categories.Categories.FirstOrDefault(c => c.CategoryId == category);
            if (master is null)
                return new(null, ReceiptTaxSelection.Unselected);
            return new(master.IncomeExpense, model?.TaxHistory is { } history
                ? ReceiptTaxRules.Initial(history, master.TaxCategoryCode, model.ConfirmedDate) : ReceiptTaxSelection.Unselected);
        }
        // Editorは準備した実スナップショットだけを検証し、候補表示用の状態を複製しない。
        void Validate(ReceiptSnapshot snapshot) => model!.ValidateReferences(snapshot);
        var editor = info is null
            ? ReceiptEditorState.Create(initial, Defaults, validateSnapshot: Validate)
            : ReceiptEditorState.Edit(info, Defaults, validateSnapshot: Validate);
        model = new(editor, static () => default,
            () => (context.Api.CachedPeople(ledger), context.Api.CachedPayments(ledger), context.Api.CachedCategories(ledger), context.Api.LedgerPermissions(ledger)),
            paymentId => context.Api.PaymentName(ledger, paymentId))
        {
            TaxHistory = taxes,
            Context = context
        };
        model.RefreshPermissions(context.Api.CachedPayments(ledger));
        model.viewingSavedReceipt = info is not null && model.permissionLost;
        return model;
    }
}
