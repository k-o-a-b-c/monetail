using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Input;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Transfers;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckTransferAutofillSave(string output)
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var masters = new PaymentServer();
        var manualTo = Guid.NewGuid();
        masters.Rows.Add(new(manualTo, masters.Mine, "手動指定先", null, null, Guid.NewGuid()));
        var server = new TransferInputServer(masters);
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
        fixture.UsePaymentPermissions(masters);
        fixture.PaymentsHandler = masters.HandleAsync;
        int currentGets = 0;
        TaskCompletionSource? gate = null;
        var status = HttpStatusCode.OK;
        fixture.TransfersHandler = async (request, token) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/suggestions", StringComparison.Ordinal))
                return PaymentServer.Json(new TransferSuggestionsInfo([], false));
            if (uri.AbsolutePath.EndsWith("/autofill", StringComparison.Ordinal) && TransferQueryValues(uri)["name"] == "7")
            {
                Interlocked.Increment(ref currentGets);
                if (gate is { } waiting)
                    await waiting.Task.WaitAsync(token);
                if (status == HttpStatusCode.Unauthorized)
                    fixture.RejectAuthentication = true;
                return status == HttpStatusCode.OK
                    ? PaymentServer.Json(new TransferAutofillInfo(masters.OtherActiveId, masters.ActiveId))
                    : new HttpResponseMessage(status);
            }
            return await server.HandleAsync(request, token);
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        Func<string>? observation = null;
        async Task Until(Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string? phase = null)
        {
            try { await Wait(condition); }
            catch (OperationCanceledException error)
            {
                throw new InvalidOperationException($"保存時の振替補完: {phase}; gets={currentGets}; writes={server.Writes.Count}; " +
                    $"name={TransferEditing?.Draft.Name}; pending={CurrentTransferPage?.ViewModel?.IsPreparingSave}; status={(int)status}; {observation?.Invoke()}", error);
            }
        }
        void Select(string field, Guid id)
        {
            var box = Find<ComboBox>(root, field);
            box.SelectedItem = box.Items.Cast<TransferPaymentChoice>().Single(row => row.Id == id);
        }

        async Task Save(bool immediate, bool manualBefore, HttpStatusCode result)
        {
            observation = null;
            await InvokeAsync(() => Find<Button>(root, "TransferRegisterPlaceholder"));
            await Until(() => TransferEditing is not null && Find<AutoSuggestBox>(root, "TransferName").IsLoaded);
            var editor = TransferEditing!;
            var amount = Find<TextBox>(root, "TransferAmount");
            var save = Find<Button>(root, "TransferSave");
            var name = Find<AutoSuggestBox>(root, "TransferName");
            var from = Find<ComboBox>(root, "TransferFrom");
            var page = TransferView;
            var positionField = page.GetType().GetField("position", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("振替の編集位置がありません。");
            object? Saved() => positionField.GetValue(page);
            static object? Part(object? saved, string property) => saved?.GetType().GetProperty(property)?.GetValue(saved);
            static string Label(object? control) => control is FrameworkElement item ? $"{item.GetType().Name}:{item.Name}" : "<なし>";
            string State()
            {
                var saved = Saved();
                return $"pageEnabled={page.IsEnabled},focus={Label(FocusManager.GetFocusedElement(root.XamlRoot))},amount='{amount.Text}'," +
                    $"selection={amount.SelectionStart}/{amount.SelectionLength}:'{amount.SelectedText}'," +
                    $"savedFocus={Label(Part(saved, "Focus"))},savedSelection={Part(saved, "SelectionStart")}/{Part(saved, "SelectionLength")}," +
                    $"retained={Part(saved, "Retained")}";
            }
            string beforeSave = "-", whileWaiting = "-", atLogin = "-";
            observation = () => $"保存前[{beforeSave}] 補完待ち[{whileWaiting}] 認証退避[{atLogin}] 現在[{State()}]";
            await Until(() => All(name).OfType<TextBox>().Any(t => t.IsLoaded) &&
                from.Items.Cast<TransferPaymentChoice>().Any(row => row.Id == masters.OtherActiveId) &&
                Find<ComboBox>(root, "TransferTo").Items.Cast<TransferPaymentChoice>().Any(row => row.Id == manualTo));
            var preGets = currentGets;
            var before = server.Writes.Count;
            var existing = server.Rows.Keys.ToHashSet();
            status = result;
            Find<TimeInputBox>(root, "TransferTime").Text = "12:34:56";
            amount.Text = "1200";
            if (immediate)
            {
                // 新名を確定する直前までは旧名の補完値で保存可能。
                await TypeTransferName(root, "Old");
                await FocusTransferControl(amount);
                await Until(() => editor.Draft.From.Source == TransferSelectionSource.Automatic &&
                    editor.Draft.From.PaymentMethodId == masters.ActiveId && editor.Draft.To.PaymentMethodId == masters.OtherActiveId && save.IsEnabled);
            }
            else
            {
                Select("TransferFrom", masters.OtherActiveId);
                if (manualBefore)
                    Select("TransferTo", manualTo);
            }
            await ActivateReceiptInputWindowAsync();
            var input = All(name).OfType<TextBox>().First(t => t.IsLoaded);
            await FocusTransferControl(input);
            input.SelectAll();
            gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                SendReceiptKey(0x37);
                if (!immediate)
                {
                    SendReceiptKey(0x09);
                    await Until(() => from.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused && editor.Draft.Name == "7" &&
                        (manualBefore || currentGets == preGets + 1));
                    if (!manualBefore)
                        Select("TransferTo", manualTo);
                    await Until(() => save.IsEnabled && editor.Draft.From.Source == TransferSelectionSource.Manual &&
                        editor.Draft.To.Source == TransferSelectionSource.Manual);
                    await FocusTransferControl(amount);
                    if (result == HttpStatusCode.Unauthorized)
                    {
                        amount.Select(1, 2);
                        Check(amount.Text == "1200" && amount.SelectedText == "20", "401の前は編集中の金額の中央2文字を選択");
                    }
                }
                using var trace = result == HttpStatusCode.Unauthorized
                    ? new RecoverySelectionTrace(output, root, amount, page, () => $"saved={Part(Saved(), "SelectionStart")}/{Part(Saved(), "SelectionLength")}; writes={server.Writes.Count - before}")
                    : null;
                // 即時保存では最後の1文字とCtrl+Enterの間でUIターンを挟まない。
                beforeSave = State();
                SendReceiptKey(0x0D, 0x11);
                object? waitingPosition = null;
                if (!manualBefore)
                {
                    await Until(() => currentGets == preGets + 1 && page.ViewModel!.IsPreparingSave && !save.IsEnabled &&
                        !page.IsEnabled && Saved() is not null);
                    waitingPosition = Saved();
                    whileWaiting = State();
                    if (result == HttpStatusCode.Unauthorized)
                        Check(ReferenceEquals(Part(waitingPosition, "Focus"), amount) && Equals(Part(waitingPosition, "SelectionStart"), 1) &&
                            Equals(Part(waitingPosition, "SelectionLength"), 2) && amount.Text == "1200",
                            $"401を返す前に金額の原文と選択位置1/2を一時退避: {observation()}");
                    Check(server.Writes.Count == before && editor.Draft.Name == "7", "登録は現条件の補完を1件だけ待ち、受信前にPOSTしない");
                    gate.SetResult();
                }

                if (result == HttpStatusCode.Unauthorized)
                {
                    await Until(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
                    atLogin = State();
                    trace!.Record("login page");
                    Check(ReferenceEquals(waitingPosition, Saved()) && Equals(Part(waitingPosition, "Retained"), true),
                        $"ログイン表示時まで補完待ちの同じ位置を保持: {observation()}");
                    status = HttpStatusCode.OK;
                    await CompleteTransferLogin(fixture, root);
                    trace.Record("login completed");
                    await Until(() => Saved() is null && ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), amount) &&
                        amount.Text == "1200" && amount.SelectionStart == 1 && amount.SelectionLength == 2 && amount.SelectedText == "20");
                    Check(currentGets == preGets + 1 && server.Writes.Count == before && ReferenceEquals(editor, TransferEditing) &&
                        editor.Draft.Name == "7" && editor.Draft.From.PaymentMethodId == masters.OtherActiveId &&
                        editor.Draft.To.PaymentMethodId == manualTo && TransferView.ViewModel!.PendingRequest is null,
                        "補完401は保存を中止。同一本人への復帰で手動入力を保持し、補完・書込を自動送信しない");
                    // 復帰処理が終了したら、利用者が欄を移る通常の整形を止めない。
                    await FocusTransferControl(Find<TextBox>(root, "TransferMemo"));
                    await Until(() => amount.Text == "1,200");
                    await FocusTransferControl(amount);
                    await Until(() => amount.Text == "1200");
                    Check(server.Writes.Count == before, "復帰後の通常のフォーカス離脱・再入場は金額の表示だけを切り替える");
                    await InvokeAsync(() => Find<Button>(root, "TransferBack"));
                    await ConfirmTransfer(root, ContentDialogResult.Secondary);
                    await Until(() => TransferEditing is null && server.Writes.Count == before);
                    return;
                }

                await Until(() => TransferEditing is null && window!.ReceiptHomeReady && server.Writes.Count == before + 1);
                var row = server.Rows.Values.Single(r => !existing.Contains(r.TransferId));
                Check(currentGets == preGets + (manualBefore ? 0 : 1) && server.Writes[before].Method == HttpMethod.Post &&
                    row.Name == "7" && row.Amount == 1200 && row.FromPaymentMethodId == masters.OtherActiveId &&
                    row.ToPaymentMethodId == (immediate ? masters.ActiveId : manualTo),
                    $"新名の補完値を採用し手動値は維持。全手動の開始前はGETなし、取得済みは共有、通常失敗は自動再試行なし（即時={immediate}、事前手動={manualBefore}、HTTP={(int)result}）");
            }
            finally
            {
                gate.TrySetResult();
                gate = null;
            }
        }

        await Save(immediate: true, manualBefore: false, HttpStatusCode.OK);
        await Save(immediate: false, manualBefore: true, HttpStatusCode.OK);
        await Save(immediate: false, manualBefore: false, HttpStatusCode.OK);
        await Save(immediate: false, manualBefore: false, HttpStatusCode.TooManyRequests);
        await Save(immediate: false, manualBefore: false, HttpStatusCode.Unauthorized);
    }
}
