using System.Net;
using System.Text.Json;
using Monetail.Domain.Text;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.WinUI.Views;
using Monetail.WinUI.Views.Ledgers;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private enum CreationPhase { Editing, Unknown, Rejected, MembershipPending, Ended }

    private sealed class LedgerCreation
    {
        public string Name { get; set; } = "";
        public LedgerCreationDraft? Draft { get; set; }
        public CreationPhase Phase { get; set; }
        public int? RejectedNameBytes { get; set; }
        public string? Notice { get; set; }
        public (int Start, int Length, double Offset) Position { get; set; }
    }

    private LedgerCreation? ledgerCreation;
    private LedgerCreateDialog? creationDialog;
    private Task creationClosing = Task.CompletedTask;
    private (Guid AccountId, string Origin)? creationOwner;

    private const string CreationMembershipNotice =
        "作成結果を確認できませんでした。現在の参加を確認できないため、再試行を終了しました。";

    private void AddFromLedgerList(object? sender, EventArgs args)
    {
        if (!LedgerNavigationBlocked && account is not null && sender is LedgerChoiceView { Order: null } page &&
            ReferenceEquals(page, OrderChoices))
            StartLedgerCreation(page);
    }

    private void StartLedgerCreation(LedgerChoiceView page)
    {
        ledgerCreation = new LedgerCreation();
        PresentLedgerCreation(page, ledgerCreation);
    }

    private void PresentLedgerCreation(LedgerChoiceView page, LedgerCreation editor)
    {
        LedgerCreateDialog dialog = new(editor.Name, NameChanged, Submit) { XamlRoot = page.XamlRoot };
        creationDialog = dialog;
        RenderLedgerCreation(dialog, editor);
        dialog.Opened += (_, _) => dialog.DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(creationDialog, dialog))
                dialog.Position = editor.Position;
        });
        creationClosing = ShowAsync();

        void NameChanged(LedgerCreateDialog source, string name)
        {
            if (!ReferenceEquals(creationDialog, source))
                return;
            editor.Name = name;
            RenderLedgerCreation(source, editor);
        }

        Task Submit(LedgerCreateDialog source, bool retryList) => SubmitLedgerCreationAsync(page, editor, source, retryList);

        async Task ShowAsync()
        {
            try
            {
                await dialog.ShowAsync();
            }
            catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                if (ReferenceEquals(creationDialog, dialog))
                {
                    creationDialog = null;
                    EndLedgerCreation();
                    ShowError("家計簿の作成ダイアログを表示できませんでした。");
                }
                return;
            }
            if (!ReferenceEquals(creationDialog, dialog))
                return;

            creationDialog = null;
            EndLedgerCreation();
            if (closed || !ReferenceEquals(page, OrderChoices))
                return;
            if (dialog.StartNew)
                StartLedgerCreation(page);
            else if (editor.Phase == CreationPhase.Rejected && currentLedger is not null)
                NavigateWorkspace(WorkspaceScreen.HomePage);
        }
    }

    private void RenderLedgerCreation(LedgerCreateDialog dialog, LedgerCreation editor)
    {
        var startNew = editor.Phase == CreationPhase.Rejected &&
            currentLedger is null && memberships.List?.Ledgers.Count is null or 0;
        var primary = startNew ? "新しい家計簿を作成" : editor.Phase switch
        {
            CreationPhase.Editing => "作成",
            CreationPhase.Unknown => "再試行",
            _ => ""
        };
        var close = startNew ? "" : editor.Phase switch
        {
            CreationPhase.Editing => "キャンセル",
            CreationPhase.Unknown => "結果未確認のまま閉じる",
            _ => "閉じる"
        };
        var canSubmit = startNew || editor.Phase == CreationPhase.Unknown && editor.RejectedNameBytes is null ||
            editor.Phase == CreationPhase.Editing && (editor.RejectedNameBytes is not int bytes ||
                SavedText.TryNormalize(editor.Name, required: true, out var name) && NameBytes(name!) < bytes);
        dialog.Render(primary, close, editor.Phase != CreationPhase.Editing, canSubmit,
            editor.Phase == CreationPhase.MembershipPending, editor.Notice);
    }

    private static int NameBytes(string name) => JsonEncodedText.Encode(name).EncodedUtf8Bytes.Length;

    private void HideLedgerCreation()
    {
        var dialog = creationDialog;
        creationDialog = null;
        dialog?.Release();
    }

    private void EndLedgerCreation()
    {
        ledgerCreation = null;
        creationOwner = null;
        HideLedgerCreation();
    }

    private void SuspendLedgerCreation()
    {
        if (creationDialog is not { } dialog || ledgerCreation is not { } editor || account is not { } creator || connection.Endpoint is not { } endpoint)
            return;
        editor.Position = dialog.Position;
        creationOwner = (creator.AuthUserId, endpoint.Value);
        HideLedgerCreation();
    }

    private async Task<bool> RecoverLedgerCreationAsync(AuthenticatedAccount authenticated, CancellationToken token)
    {
        if (creationOwner is not { } owner || ledgerCreation is not { } editor)
            return false;
        await creationClosing.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        if (closed || !ReferenceEquals(editor, ledgerCreation))
            return false;
        if (owner.AccountId != authenticated.AuthUserId || owner.Origin != connection.Endpoint?.Value ||
            OrderChoices is not { } page)
        {
            EndLedgerCreation();
            DiscardLedgerContents();
            ClearLedger();
            return false;
        }

        creationOwner = null;
        account = authenticated;
        ReleaseAuthentication();
        RevealMembershipWorkspace();
        if (management is { } settings)
        {
            settings.Context.Rebind(connection.Api);
            settings.AccountName = authenticated.DisplayName;
        }
        editor.Notice = editor.Phase switch
        {
            CreationPhase.MembershipPending => CreationMembershipNotice + " 参加中の家計簿一覧の取得を再試行してください。",
            CreationPhase.Editing => "再ログインしました。作成するには入力を確認してください。",
            _ => editor.Notice
        };
        PresentLedgerCreation(page, editor);
        return true;
    }

    private Task SubmitLedgerCreationAsync(LedgerChoiceView page, LedgerCreation editor, LedgerCreateDialog dialog, bool retryList)
    {
        var api = connection.Api;
        bool Current() => !closed && authentication is null && ReferenceEquals(dialog, creationDialog) &&
            ReferenceEquals(page, OrderChoices) && ReferenceEquals(api, connection.Api);
        if (!Current())
            return Task.CompletedTask;

        void Report(string notice)
        {
            if (!Current())
                return;
            editor.Notice = notice;
            RenderLedgerCreation(dialog, editor);
        }

        async Task RefreshAsync()
        {
            memberships.BeginRefresh();
            page.Render(memberships);
            try
            {
                var list = await api.ListLedgersAsync(lifetime.Token);
                if (Current() && !AcceptLedgerList(api, list) && Current())
                {
                    editor.Phase = CreationPhase.Ended;
                    Report(CreationMembershipNotice);
                }
            }
            catch (Exception error) when (error is ApiConnectionException or LedgerRequestException)
            {
                if (Current())
                {
                    FailMembershipRead();
                    Report(CreationMembershipNotice + " 参加中の家計簿一覧を取得できませんでした。");
                }
            }
            catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
            {
                if (Current())
                {
                    FailMembershipRead();
                    throw;
                }
            }
        }

        if (retryList)
            return RunAsync(RefreshAsync, Report);

        var replay = editor.Phase == CreationPhase.Unknown;
        if (!replay)
        {
            try
            {
                var name = LedgerCreationDraft.ValidateName(editor.Name);
                if (editor.Draft?.Name != name)
                    editor.Draft = new LedgerCreationDraft(name);
            }
            catch (FormatException error)
            {
                dialog.ShowNameError(error.Message);
                return Task.CompletedTask;
            }
        }
        var draft = editor.Draft!;
        return RunAsync(async () =>
        {
            try
            {
                var list = await api.CreateLedgerAsync(draft, replay: replay, token: lifetime.Token);
                if (Current())
                {
                    EndLedgerCreation();
                    AcceptLedgerList(api, list);
                }
            }
            catch (LedgerRequestException error) when (Current())
            {
                switch (error.StatusCode)
                {
                    case HttpStatusCode.UnprocessableEntity:
                        editor.Draft = null;
                        editor.Phase = CreationPhase.Rejected;
                        Report(replay
                            ? "作成結果を確認できませんでした。この要求の再試行を終了しました。"
                            : "作成要求の内容が一致しません。この要求は終了しました。新しい作成操作を開始してください。");
                        break;
                    case HttpStatusCode.RequestEntityTooLarge:
                    case HttpStatusCode.UnsupportedMediaType:
                        if (!replay)
                            editor.Draft = null;
                        if (error.StatusCode == HttpStatusCode.RequestEntityTooLarge)
                            editor.RejectedNameBytes = NameBytes(draft.Name);
                        var message = error.StatusCode == HttpStatusCode.UnsupportedMediaType ? "通信形式に問題があります。" :
                            replay ? "送信データ量が上限を超えています。" : "送信データ量が上限を超えています。名前を短くしてください。";
                        Report(replay ? message + " 作成結果は未確認です。元の要求を保持しています。" : message);
                        break;
                    case HttpStatusCode.NotFound when replay:
                        editor.Draft = null;
                        editor.Phase = CreationPhase.MembershipPending;
                        Report(CreationMembershipNotice);
                        await RefreshAsync();
                        break;
                    default:
                        if (!replay)
                        {
                            editor.Draft = null;
                            throw;
                        }
                        Report(error.StatusCode == HttpStatusCode.ServiceUnavailable
                            ? "サーバーが一時的に利用できません。 作成結果は未確認です。元の要求を保持しています。"
                            : "再試行は拒否されました。作成結果は未確認です。元の要求を保持しています。");
                        break;
                }
            }
            catch (AuthenticationRejectedException) when (!Current()) { }
            catch (Exception error) when (error is ApiConnectionException or AuthenticationContextChangedException or OperationCanceledException)
            {
                if (!Current())
                    return;
                editor.Phase = CreationPhase.Unknown;
                editor.RejectedNameBytes = null;
                Report("作成結果を確認できませんでした。同じ要求で再試行してください。");
                if (error is AuthenticationContextChangedException)
                    throw;
            }
        }, Report);
    }
}
