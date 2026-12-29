using Monetail.Windows.Authentication;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Views;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    // 通常の編集中は一覧が所有。Shellは認証をまたぐ場合だけモデルと画面上の位置を退避する。
    private (Guid AccountId, string Origin, LedgerCreateViewModel Editor,
        (int Start, int Length, double Offset) Position, Task Closing)? creationOwner;
    private Task departingCreation = Task.CompletedTask;

    private void EndLedgerCreation()
    {
        creationOwner = null;
        if (OrderChoices is { CreationClosing.IsCompleted: false } page)
        {
            departingCreation = page.CreationClosing;
            page.CloseCreation();
        }
    }

    private void SuspendLedgerCreation()
    {
        if (OrderChoices is not { Creation: { } dialog } page || account is not { } creator || connection.Endpoint is not { } endpoint)
            return;
        creationOwner = (creator.AuthUserId, endpoint.Value, dialog.Model, dialog.Position, page.CreationClosing);
        page.CloseCreation();
    }

    private async Task<bool> RecoverLedgerCreationAsync(AuthenticatedAccount authenticated, CancellationToken token)
    {
        if (creationOwner is not { } owner)
            return false;
        await owner.Closing.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        if (closed || creationOwner != owner)
            return false;
        if (owner.AccountId != authenticated.AuthUserId || owner.Origin != connection.Endpoint?.Value || OrderChoices is not { } page)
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
        owner.Editor.Resume();
        page.ShowCreation(owner.Editor, owner.Position);
        return true;
    }

    private Task SubmitLedgerCreationAsync(LedgerChoiceView page, LedgerCreateViewModel editor, bool retryList)
    {
        var api = connection.Api;
        var owner = account?.AuthUserId;
        bool Current() => !closed && authentication is null && account?.AuthUserId == owner &&
            ReferenceEquals(page, OrderChoices) && ReferenceEquals(page.Creation?.Model, editor) && ReferenceEquals(api, connection.Api);

        if (!Current() || retryList != editor.NeedsMembership)
            return Task.CompletedTask;
        if (!retryList)
        {
            try
            {
                editor.PrepareSubmission();
            }
            catch (FormatException error)
            {
                page.Creation!.ShowNameError(error.Message);
                return Task.CompletedTask;
            }
        }
        return RunAsync(async () =>
        {
            try
            {
                if (!retryList)
                {
                    var saved = await editor.SubmitPreparedAsync(api, lifetime.Token);
                    if (!Current())
                        return;
                    if (saved is not null)
                    {
                        page.CloseCreation();
                        AcceptLedgerList(api, saved);
                        return;
                    }
                }
                if (!editor.NeedsMembership)
                    return;
                // 正規の再送404では旧POSTを終了済み。以後はこの一覧GETだけを再試行する。
                page.Creation?.Render();
                memberships.BeginRefresh();
                page.Render(memberships);
                try
                {
                    var list = await api.ListLedgersAsync(lifetime.Token);
                    if (Current() && !AcceptLedgerList(api, list))
                        editor.MembershipRead();
                }
                catch (Exception error) when (MembershipReadFailure(error, "参加中の家計簿一覧を取得できませんでした。") is { } message)
                {
                    if (Current())
                    {
                        FailMembershipRead();
                        editor.ShowFailure(message);
                    }
                }
                catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
                {
                    if (Current())
                        FailMembershipRead();
                    throw;
                }
            }
            catch (Exception error) when (!Current() && error is AuthenticationRejectedException or AuthenticationContextChangedException) { }
        }, message =>
        {
            if (Current())
                editor.ShowFailure(message);
        });
    }
}
