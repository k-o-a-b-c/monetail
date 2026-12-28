using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Navigation;
using Monetail.WinUI.Input;
using Monetail.Windows.Client.Ledgers;
using System.Text.Json;

namespace Monetail.WinUI.Views.Ledgers;

public sealed partial class LedgerCreatePage : Page
{
    private readonly FormKeyboard keyboard;

    public LedgerCreatePage()
    {
        InitializeComponent();
        SingleLineTextPaste.Attach(NewLedgerName);
        keyboard = new FormKeyboard(this, CreateLedgerButton, NotifyCreateAsync, NewLedgerName);
    }

    public event EventHandler<string>? CreateRequested;
    public event RoutedEventHandler? RefreshRequested;
    public event RoutedEventHandler? LogoutRequested;
    public event RoutedEventHandler? CancelRequested;
    internal bool ReturnToList { get; private set; }

    protected override void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        var (emptyMembership, returnToList) = ((bool, bool))args.Parameter;
        ReturnToList = returnToList;
        PageTitle.Text = emptyMembership ? "家計簿がありません" : "家計簿の作成";
        foreach (var element in new FrameworkElement[] { NoLedgersNotice, CreateSectionTitle, InvitationDivider,
            InvitationSection, RefreshLedgersButton, LogoutDivider, CreatePageLogoutButton })
            element.Visibility = emptyMembership ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowNameError(string message)
    {
        LedgerNameError.Text = message;
        LedgerNameError.Visibility = Visibility.Visible;
        AutomationProperties.SetHelpText(NewLedgerName, message);
        NewLedgerName.Focus(FocusState.Programmatic);
    }

    private int? rejectedNameBytes;

    internal void RejectCapacity(string normalized)
    {
        rejectedNameBytes = JsonEncodedText.Encode(normalized).EncodedUtf8Bytes.Length;
        CreateLedgerButton.IsEnabled = false;
    }

    private void NameChanged(object sender, TextChangedEventArgs args)
    {
        if (rejectedNameBytes is int size)
        {
            CreateLedgerButton.IsEnabled = !CreationUnknown &&
                Monetail.Domain.Text.SavedText.TryNormalize(NewLedgerName.Text, required: true, out var name) &&
                JsonEncodedText.Encode(name!).EncodedUtf8Bytes.Length < size;
        }
        if (LedgerNameError is null || LedgerNameError.Visibility != Visibility.Visible)
            return;
        try
        {
            LedgerCreationDraft.ValidateName(NewLedgerName.Text);
            LedgerNameError.Text = "";
            LedgerNameError.Visibility = Visibility.Collapsed;
            AutomationProperties.SetHelpText(NewLedgerName, "");
        }
        catch (FormatException)
        {
            // 検証の正本はClient。同じ不正入力なら既存エラーを維持する。
        }
    }

    private enum CreationPhase { Editing, Unknown, MembershipPending, Ended, Conflict, ConflictAfterUnknown }
    private CreationPhase phase;
    public bool CreationUnknown => phase == CreationPhase.Unknown;
    public bool CreationEnded => phase is CreationPhase.MembershipPending or CreationPhase.Ended || CreationConflict;
    internal bool CreationConflict => phase is CreationPhase.Conflict or CreationPhase.ConflictAfterUnknown;
    internal bool CreationInitiallyRejected => phase == CreationPhase.Conflict;
    public bool MembershipPending => phase == CreationPhase.MembershipPending;

    public void ShowCreationRecovery(bool ended, bool checkMembership = false)
    {
        phase = checkMembership ? CreationPhase.MembershipPending :
            ended ? CreationPhase.Ended : CreationPhase.Unknown;
        NewLedgerName.IsReadOnly = true;
        CreateLedgerButton.Content = "再試行";
        if (CreationEnded)
        {
            CreateLedgerButton.Visibility = Visibility.Collapsed;
            RefreshLedgersButton.Visibility = Visibility.Collapsed;
            CreatePageLogoutButton.Visibility = Visibility.Collapsed;
        }
        CancelLedgerCreation.Content = CreationEnded ? "閉じる" : "キャンセル";
        CancelLedgerCreation.Visibility = Visibility.Visible;
    }

    internal void ShowCreationConflict(bool canStartNew)
    {
        var wasUnknown = CreationUnknown;
        ShowCreationRecovery(ended: true);
        phase = wasUnknown ? CreationPhase.ConflictAfterUnknown : CreationPhase.Conflict;
        if (canStartNew)
            CancelLedgerCreation.Content = "新しい家計簿を作成";
    }

    public void ShowEmptyMembership() => MembershipResult.Visibility = Visibility.Visible;

    private Task NotifyCreateAsync()
    {
        if (!CreationEnded && CreateLedgerButton.IsEnabled)
            CreateRequested?.Invoke(this, NewLedgerName.Text);
        return Task.CompletedTask;
    }

    private void RequestCreate(object sender, RoutedEventArgs args) => _ = NotifyCreateAsync();
    private void RequestRefresh(object sender, RoutedEventArgs args)
    {
        MembershipResult.Visibility = Visibility.Collapsed;
        RefreshRequested?.Invoke(this, args);
    }
    private void RequestLogout(object sender, RoutedEventArgs args) => LogoutRequested?.Invoke(this, args);
    private void RequestCancel(object sender, RoutedEventArgs args) => CancelRequested?.Invoke(this, args);
}
