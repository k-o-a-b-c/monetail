using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using Monetail.Domain.Text;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Records;

namespace Monetail.Windows.Presentation.Receipts;

public sealed partial class ReceiptEditorViewModel
{
    private string? confirmedShop;
    private bool shopDirty, locationManual, retryAutofill, historyPermissionFailed;
    private PeoplePermissions? historyPermissions;
    private CancellationTokenSource? suggestionsRead, autofillRead;
    private Task<bool>? autofillTask;
    private ReceiptSuggestionKind? searching;
    private Guid? itemCategory;
    private readonly Dictionary<ReceiptSuggestionKind, (ReceiptSuggestionQuery Query, string[] Names)> historyCache = [];
    private readonly Dictionary<ReceiptSuggestionKind, string> historyErrors = [];
    [ObservableProperty] private string? autofillError;
    public event Action? HistoryApplied;
    public event Func<Task>? HistoryMembershipLost;
    public bool HasUnconfirmedShop => shopDirty;
    public string? HistoryError(ReceiptSuggestionKind kind) => historyErrors.GetValueOrDefault(kind);

    public void SelectPayment(Guid? id)
    {
        if (!IsReadOnly)
            ParentInput.SelectPayment(id);
    }
    public void MarkLocationManual()
    {
        if (!IsReadOnly)
            locationManual = true;
    }

    public void ShopTextEdited()
    {
        if (IsReadOnly)
            return;
        shopDirty = true;
        CancelAutofill();
        AutofillError = null;
    }

    public void CloseSuggestions()
    {
        var previous = suggestionsRead;
        suggestionsRead = null;
        searching = null;
        previous?.Cancel();
    }

    private void ChangeItemScope()
    {
        if (searching == ReceiptSuggestionKind.ItemName)
            CloseSuggestions();
        if (itemCategory != Editor.SelectedGroup?.CategoryId)
        {
            itemCategory = Editor.SelectedGroup?.CategoryId;
            historyCache.Remove(ReceiptSuggestionKind.ItemName);
            historyErrors.Remove(ReceiptSuggestionKind.ItemName);
        }
    }
    private void CancelAutofill()
    {
        if (autofillRead is not { } previous)
            return;
        autofillRead = null;
        autofillTask = null;
        retryAutofill = true;
        previous.Cancel();
    }
    private void ResetHistoryReads()
    {
        CloseSuggestions();
        CancelAutofill();
        historyCache.Clear();
        historyErrors.Clear();
        AutofillError = null;
    }
    private ReceiptSuggestionQuery? SuggestionQuery(ReceiptSuggestionKind kind, string text) => kind switch
    {
        ReceiptSuggestionKind.ShopName => new(kind, q: text),
        ReceiptSuggestionKind.ShopLocation when !shopDirty && !string.IsNullOrEmpty(confirmedShop) => new(kind, confirmedShop, q: text),
        ReceiptSuggestionKind.ItemName when !shopDirty && !string.IsNullOrEmpty(confirmedShop) && Editor.SelectedGroup is { } group =>
            new(kind, confirmedShop, group.CategoryId, text),
        _ => null
    };

    public async Task<IReadOnlyList<string>> SearchHistoryAsync(ReceiptSuggestionKind kind, string text, CancellationToken token)
    {
        CloseSuggestions();
        if (IsReadOnly || IsDialogOpen || token.IsCancellationRequested || Context is not { } context || SuggestionQuery(kind, text) is not { } query)
            return [];
        if (historyCache.TryGetValue(kind, out var cached) && cached.Query == query)
            return cached.Names;
        historyCache.Remove(kind);
        var api = context.Api;
        var permissions = Permissions;
        using var read = CancellationTokenSource.CreateLinkedTokenSource(context.WindowToken, token);
        suggestionsRead = read;
        searching = kind;
        bool Current() => ReferenceEquals(suggestionsRead, read) && !read.IsCancellationRequested && ReferenceEquals(Context, context) && ReferenceEquals(context.Api, api);
        try
        {
            var result = await api.GetReceiptSuggestionsAsync(context.LedgerId, query, read.Token);
            if (Current() && !IsReadOnly && !IsDialogOpen && Permissions == permissions && SuggestionQuery(kind, text) == query)
            {
                historyErrors.Remove(kind);
                historyCache[kind] = (query, result.Suggestions);
                return result.Suggestions;
            }
        }
        catch (Exception error) when (HistoryFailure(error))
        {
            if (Current())
            {
                historyErrors[kind] = HistoryMessage(error, autofill: false);
                await HandleHistoryFailureAsync(error);
            }
        }
        finally
        {
            if (ReferenceEquals(suggestionsRead, read))
            {
                suggestionsRead = null;
                searching = null;
            }
        }
        return [];
    }

    // 初回の保存・更新・流用だけが呼ぶ。通常の確定で進行中の補完も、適用完了まで待つ。
    public async Task<bool> ConfirmShopForSaveAsync(string raw, CancellationToken token)
    {
        if (Context is not { } context)
            return false;
        var api = context.Api;
        var permissions = Permissions;
        var version = RecoveryVersion;
        var applying = ConfirmShop(raw, explicitConfirmation: false, context, token);
        var shop = confirmedShop;
        try
        {
            return await applying.WaitAsync(token) && !token.IsCancellationRequested && !context.WindowToken.IsCancellationRequested &&
                ReferenceEquals(Context, context) && ReferenceEquals(context.Api, api) && Permissions == permissions &&
                RecoveryVersion == version && !IsReadOnly && !IsDialogOpen && !shopDirty && confirmedShop == shop;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
    }

    // 旧店の自動値は同期的に取り除く。明細・科目・日付や手動設定は変更しない。
    private bool CommitShop(string raw)
    {
        if (!shopDirty && raw == confirmedShop)
            return false;
        if (!SavedText.TryNormalize(raw, required: true, out var value))
        {
            shopDirty = true;
            throw new ReceiptInputException("shopName", "店名を1〜100文字で入力してください。");
        }
        shopDirty = false;
        Editor.Header.ShopName = value!;
        if (value == confirmedShop)
        {
            if (value != raw)
                HistoryApplied?.Invoke();
            return false;
        }
        CancelAutofill();
        CloseSuggestions();
        historyCache.Remove(ReceiptSuggestionKind.ShopLocation);
        historyCache.Remove(ReceiptSuggestionKind.ItemName);
        historyErrors.Clear();
        confirmedShop = value;
        retryAutofill = false;
        locationManual = false;
        Editor.Header.ShopLocation = null;
        ParentInput.TryAutofillPayment(null);
        ParentInput.TryAutofillTaxInclusion(null);
        ParentInput.TryAutofillTaxRounding(null);
        AutofillError = null;
        HistoryApplied?.Invoke();
        return true;
    }

    public Task ConfirmShopAsync(string value, bool explicitConfirmation, CancellationToken token)
    {
        if (Context is not { } context)
            return Task.CompletedTask;
        try { return ConfirmShop(value, explicitConfirmation, context, token); }
        catch (ReceiptInputException error)
        {
            AutofillError = error.Message;
            return Task.CompletedTask;
        }
    }

    private Task<bool> ConfirmShop(string raw, bool explicitConfirmation, RecordEditorContext context, CancellationToken token)
    {
        if (IsReadOnly || IsDialogOpen || context.WindowToken.IsCancellationRequested || token.IsCancellationRequested)
            return Task.FromResult(false);
        var changed = CommitShop(raw);
        if (confirmedShop is not { Length: > 0 } shop || Permissions is not { CurrentRole: not null } permissions ||
            !ReferenceEquals(Context, context) || shopDirty || IsReadOnly)
            return Task.FromResult(false);
        if (!changed && autofillTask is { } pending)
            return pending;
        if (!changed && !(explicitConfirmation && retryAutofill))
            return Task.FromResult(true);

        retryAutofill = false;
        AutofillError = null;
        if (!ParentInput.CanAutofillTaxInclusion && !ParentInput.CanAutofillTaxRounding &&
            (permissions.MyPersonId is null || locationManual && !ParentInput.CanAutofillPayment))
            return Task.FromResult(true);
        var read = CancellationTokenSource.CreateLinkedTokenSource(context.WindowToken, token);
        autofillRead = read;
        var task = ReadAutofillAsync(context, shop, permissions, read);
        if (ReferenceEquals(autofillRead, read))
            autofillTask = task;
        return task;
    }

    private async Task<bool> ReadAutofillAsync(RecordEditorContext context, string shop, PeoplePermissions permissions, CancellationTokenSource read)
    {
        var api = context.Api;
        bool Current() => ReferenceEquals(autofillRead, read) && !read.IsCancellationRequested && ReferenceEquals(Context, context) &&
            ReferenceEquals(context.Api, api) && !IsReadOnly && Permissions == permissions && shop == confirmedShop && !shopDirty;
        try
        {
            var result = await api.GetReceiptAutofillAsync(context.LedgerId, new(shop), read.Token);
            if (!Current())
                return false;
            ApplyAutofill(result, permissions);
            HistoryApplied?.Invoke();
            return true;
        }
        catch (Exception error) when (HistoryFailure(error))
        {
            if (!ReferenceEquals(autofillRead, read) || read.IsCancellationRequested || !ReferenceEquals(Context, context) ||
                !ReferenceEquals(context.Api, api))
                return false;
            retryAutofill = true;
            AutofillError = HistoryMessage(error, autofill: true);
            await HandleHistoryFailureAsync(error);
            return error is not (AuthenticationRejectedException or AuthenticationContextChangedException or OperationCanceledException or
                ReceiptRequestException { StatusCode: HttpStatusCode.NotFound }) && Current();
        }
        finally
        {
            if (ReferenceEquals(autofillRead, read))
            {
                autofillRead = null;
                autofillTask = null;
                retryAutofill |= read.IsCancellationRequested;
            }
            read.Dispose();
        }
    }

    private void ApplyAutofill(ReceiptAutofillInfo result, PeoplePermissions permissions)
    {
        if (!locationManual && permissions.MyPersonId.HasValue)
            Editor.Header.ShopLocation = result.ShopLocation;
        var (people, methods, _, _) = Masters;
        var method = methods?.PaymentMethods.FirstOrDefault(p => p.PaymentMethodId == result.PaymentMethodId && p.OwnerPersonId == permissions.MyPersonId);
        var owner = people?.People.FirstOrDefault(p => p.PersonId == method?.OwnerPersonId);
        ParentInput.TryAutofillPayment(ConfirmedDate is DateOnly day && method is not null && owner is not null &&
            EligiblePayment(day, method, owner, permissions) ? method.PaymentMethodId : null);
        ParentInput.TryAutofillTaxInclusion(result.TaxInclusionMode);
        ParentInput.TryAutofillTaxRounding(result.TaxRoundingMode);
    }

    private static bool HistoryFailure(Exception error) => error is ReceiptRequestException or LedgerRequestException or
        AuthenticationRejectedException or AuthenticationContextChangedException or ApiConnectionException or
        OperationCanceledException or HttpRequestException or IOException;

    private async Task HandleHistoryFailureAsync(Exception error)
    {
        if (error is AuthenticationRejectedException or AuthenticationContextChangedException)
            AuthenticationRequired?.Invoke();
        else if (error is ReceiptRequestException { StatusCode: HttpStatusCode.NotFound } && Context is { } context)
        {
            // 初回404は編集を削除済みとしない。所属確認は候補を閉じても中断しない。
            using var check = recovery.Begin(context.WindowToken);
            if (check is null)
                return;
            var api = context.Api;
            bool Current() => recovery.IsCurrent(check) && ReferenceEquals(Context, context) && ReferenceEquals(context.Api, api);
            historyPermissionFailed = true;
            Refresh();
            try
            {
                await api.ConfirmReceiptHistoryAccessAsync(context.LedgerId, check.Token);
                if (!Current())
                    return;
                historyPermissionFailed = false;
                recovery.State = RecordEditorRecovery.Phase.Ready;
                RefreshPermissions(api.CachedPayments(context.LedgerId));
                if (!IsReadOnly)
                    ShowNotice("履歴を取得できませんでした。入力は続けられます。");
            }
            catch (Exception subsequent) when (HistoryFailure(subsequent))
            {
                if (!Current())
                    return;
                if (subsequent is AuthenticationRejectedException or AuthenticationContextChangedException)
                    AuthenticationRequired?.Invoke();
                else if (Permissions is { CurrentRole: null } && HistoryMembershipLost is { } lost)
                    await lost();
                else
                    recovery.State = RecordEditorRecovery.Phase.Failed;
            }
            finally
            {
                if (recovery.Finish(check))
                    Refresh();
            }
        }
    }

    private static string HistoryMessage(Exception error, bool autofill) => error switch
    {
        ApiConnectionException { SizeFailure: ResponseSizeFailure.SearchResult } => "取得データ量が上限を超えています。検索条件を絞り込んでください。",
        ApiConnectionException { SizeFailure: ResponseSizeFailure.FixedResponse } => "取得データ量が上限を超えています。",
        ReceiptRequestException { StatusCode: HttpStatusCode.BadRequest } => "入力内容を確認してください。",
        ReceiptRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "操作回数の上限に達しました。時間をおいて再試行してください。",
        ReceiptRequestException { StatusCode: HttpStatusCode.ServiceUnavailable } => "サーバーが一時的に利用できません。",
        ApiConnectionException { InnerException: OperationCanceledException } => "通信がタイムアウトしました。",
        ApiConnectionException { InnerException: IOException or HttpRequestException } => "サーバーと通信できませんでした。",
        _ => autofill ? "基本情報を補完できませんでした。手動で入力できます。" : "候補を取得できませんでした。"
    };
}
