using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private static int uiThreadId, invocationSequence;
    private sealed class InvocationRejectedException(string reason) : InvalidOperationException("UI Invoke rejected: " + reason)
    {
        internal string Reason { get; } = reason;
    }

    private static void TraceInvocation(string message)
    {
        // Content/Tag/Text、HTTP本文、認証情報、接続先は記録しない。
        if (invokeTracePath is not null)
            File.AppendAllText(invokeTracePath, $"{DateTimeOffset.UtcNow:O} thread={Environment.CurrentManagedThreadId}; {message}{Environment.NewLine}");
    }
    private static string TargetState(Button button) =>
        $"id={RuntimeHelpers.GetHashCode(button)}; name={button.Name}; loaded={button.IsLoaded}; root={button.XamlRoot is not null}; rootId={(button.XamlRoot is { } root ? RuntimeHelpers.GetHashCode(root) : 0)}; host={button.XamlRoot?.IsHostVisible}; enabled={button.IsEnabled}; visible={VisibleAncestors(button)}; size={button.ActualWidth > 0 && button.ActualHeight > 0}";
    private static bool VisibleAncestors(DependencyObject target)
    {
        for (DependencyObject? current = target; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }
    // UIA Invokeは座標クリックではないため、レイアウト前の寸法0だけでは拒否しない。
    private static bool InvokeTargetReady(Button button) =>
        Environment.CurrentManagedThreadId == uiThreadId && button.DispatcherQueue.HasThreadAccess &&
        button.IsLoaded && button.XamlRoot is { IsHostVisible: true } && button.IsEnabled &&
        VisibleAncestors(button);

    private static void Invoke(Button button, [CallerFilePath] string caller = "", [CallerLineNumber] int line = 0)
    {
        var sequence = Interlocked.Increment(ref invocationSequence);
        TraceInvocation($"invoke={sequence}; phase=begin; caller={Path.GetFileName(caller)}:{line}; uiThread={Environment.CurrentManagedThreadId == uiThreadId}");
        // UIプロパティを読む前にスレッドを検証し、不正な参照をネイティブPeerへ渡さない。
        if (Environment.CurrentManagedThreadId != uiThreadId) throw new InvocationRejectedException("wrong_thread");
        TraceInvocation($"invoke={sequence}; phase=target; {TargetState(button)}");
        if (!InvokeTargetReady(button)) throw new InvocationRejectedException("not_ready");
        TraceInvocation($"invoke={sequence}; phase=create_peer");
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button)
            ?? throw new InvalidOperationException("ButtonのAutomationPeerがありません。");
        TraceInvocation($"invoke={sequence}; phase=get_pattern; peer={peer.GetType().Name}");
        var provider = peer.GetPattern(PatternInterface.Invoke) as IInvokeProvider
            ?? throw new InvalidOperationException("ButtonのInvokeパターンがありません。");
        TraceInvocation($"invoke={sequence}; phase=invoke_provider");
        provider.Invoke();
        TraceInvocation($"invoke={sequence}; phase=returned");
    }

    private static async Task InvokeAsync(Func<Button> resolve, [CallerFilePath] string caller = "", [CallerLineNumber] int line = 0)
    {
        if (Environment.CurrentManagedThreadId != uiThreadId) throw new InvocationRejectedException("wrong_thread");
        // 待機の各回で現在の対象を取得し、検証とInvokeを同じUIターンで実行する。
        // 共通Waitの15秒上限は変えず、一度Invokeした操作を再送しない。
        DialogDisplay? opening = null;
        await Wait(() =>
        {
            var target = resolve();
            if (!InvokeTargetReady(target)) return false;
            var app = (App)Current;
            var root = target.XamlRoot;
            var before = app.DialogForInput(root);
            if (before is not null && ObserveDialog(before).Opening && All(before).Contains(target))
                return false;
            Invoke(target, caller, line);
            var after = app.DialogForInput(root);
            if (after is not null && !ReferenceEquals(before, after))
                opening = ObserveDialog(after, newDisplay: true);
            return true;
        });
        if (opening is not null)
            await Wait(() => !opening.Opening);
    }

    // スモークの実Windowが持つ表示参照を使用する。フッター名・入力値・フォーカスから推測しない。
    private ContentDialog? DialogForInput(XamlRoot? host)
    {
        if (window?.Content is not FrameworkElement root || host is null || !ReferenceEquals(root.XamlRoot, host))
            return null;
        if (TransferRuntime("orderLeaveDialog") is ContentDialog departure)
            return departure;
        if (CurrentReceiptPage is { } receipt) return EditorConfirmation(receipt);
        if (CurrentTransferPage is { } transfer) return EditorConfirmation(transfer);
        var feature = ManagementFeature(root);
        if (feature?.GetType().GetField("dialog", System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance)?.GetValue(feature) is ContentDialog management)
            return management;
        return (ContentDialog?)LedgerDialog<Monetail.WinUI.Views.Ledgers.LedgerCreateDialog>()
            ?? (ContentDialog?)LedgerDialog<Monetail.WinUI.Views.Ledgers.LedgerRenameDialog>()
            ?? LedgerDialog<Monetail.WinUI.Views.Ledgers.LedgerDeleteDialog>();
    }

    private sealed class DialogDisplay
    {
        internal bool Opening;
        internal bool Closed;
    }

    private static readonly ConditionalWeakTable<ContentDialog, DialogDisplay> observedDialogs = new();
    private static void ObserveDialogs(FrameworkElement root)
    {
        foreach (var name in new[] { "ReceiptConfirmationDialog", "TransferConfirmationDialog" })
            if (root.FindName(name) is ContentDialog dialog)
                ObserveDialog(dialog);
    }
    private static bool DialogInputReady(ContentDialog dialog)
    {
        var display = ObserveDialog(dialog);
        return dialog.IsLoaded && !display.Opening && !display.Closed;
    }

    private static DialogDisplay ObserveDialog(ContentDialog dialog, bool newDisplay = false)
    {
        if (observedDialogs.TryGetValue(dialog, out var display))
            return display;
        // 呼出し前後で新しく現れた表示は、そのUIターンのうちに購読する。
        // 遅れて初観測したLoaded済みの表示に、過去のOpenedを要求しない。
        display = new DialogDisplay { Opening = newDisplay || !dialog.IsLoaded };
        observedDialogs.Add(dialog, display);
        var id = RuntimeHelpers.GetHashCode(dialog);
        var name = dialog.Name;
        TraceInvocation($"dialog={name}; id={id}; event=observed; loaded={dialog.IsLoaded}");
        // 認証復帰で同じオブジェクトを再表示する場合だけ、新しい表示回に切り替える。
        dialog.Loading += (_, _) =>
        {
            if (!display.Closed) return;
            display.Closed = false;
            display.Opening = true;
        };
        dialog.Opened += (_, _) =>
        {
            display.Opening = false;
            display.Closed = false;
            TraceInvocation($"dialog={name}; id={id}; event=opened");
        };
        dialog.Closing += (_, _) => TraceInvocation($"dialog={name}; id={id}; event=closing");
        dialog.Closed += (_, _) =>
        {
            display.Opening = false;
            display.Closed = true;
            TraceInvocation($"dialog={name}; id={id}; event=closed");
        };
        return display;
    }

    private async Task CheckInvocationGuards(FrameworkElement root)
    {
        static bool Rejects(Button button, string reason)
        {
            try { Invoke(button); return false; }
            catch (InvocationRejectedException error) { return error.Reason == reason; }
        }
        var button = Find<Button>(root, "SettingsButton");
        Check(Rejects(new Button(), "not_ready"), "未接続ButtonはAutomationPeerを作成する前に拒否");
        Check(await Task.Run(() => Rejects(button, "wrong_thread")), "別スレッドのInvokeはUIプロパティ/Peerへ触れる前に拒否");
        button.Visibility = Visibility.Collapsed;
        Check(Rejects(button, "not_ready"), "Loadedでも非表示のButtonはInvokeしない");
        button.Visibility = Visibility.Visible;
        button.IsEnabled = false;
        Check(Rejects(button, "not_ready"), "Loadedでも無効なButtonはInvokeしない");
        button.IsEnabled = true;
        await Wait(() => InvokeTargetReady(button));
    }
}
