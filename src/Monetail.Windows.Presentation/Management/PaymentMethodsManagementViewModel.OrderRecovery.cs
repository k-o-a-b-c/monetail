using CommunityToolkit.Mvvm.Input;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Management;

public sealed partial class PaymentMethodsManagementViewModel
{
    // 所有者別PUTの404だけは人物と支払方法の両方が必要。後段が失敗しても成功した人物GETを繰り返さない。
    private PeopleInfo? checkedOrderPeople;
    private bool CheckingOrder => IsOrdering && recovery.CheckingOrder(OrderOwner);
    public bool CanRetryOrderRead => CheckingOrder && !orderDenied &&
        (Context.CanRetryPermissionCheck || Context.CanOperate && IsAdmin);

    [RelayCommand(CanExecute = nameof(CanRetryOrderRead))]
    private Task RetryOrderReadAsync() => CanRetryOrderRead ? RetryOrderListsAsync() : Task.CompletedTask;

    private Task RetryOrderListsAsync() => recovery.RetryTargetAsync(Context, token => ReadOrderListsAsync(token), OrderReadFailed);

    private void OrderReadFailed(string message)
    {
        if (IsOrdering)
        {
            OrderNoticeInformational = false;
            OrderNotice = message;
        }
        else ListError = message;
    }

    private void ApplyLists(PeopleInfo people, PaymentMethodsInfo payments)
    {
        checkedOrderPeople = null;
        recovery.AcceptOrderLists();
        People = people;
        if (IsOrdering && people.People.FirstOrDefault(p => p.PersonId == OrderOwner) is { } owner)
            OrderOwnerName = owner.Name;
        Apply(payments);
    }

    private async Task ReadOrderListsAsync(CancellationToken token, bool resuming = false)
    {
        var current = recovery.CaptureTarget(Context, resuming);
        bool Permitted()
        {
            if (IsAdmin && (!IsOrdering || !orderDenied)) return true;
            if (Context.Permissions is not null && IsOrdering) orderDenied = true;
            OrderReadFailed(Context.Permissions is null ? ManagementContext.PermissionCheckFailure : MasterListRecovery.AccessLost);
            return false;
        }
        await recovery.ReadTargetAsync(current, Permitted, async () =>
        {
            var people = checkedOrderPeople ?? await Context.Api.ListPeopleAsync(Context.LedgerId, token);
            token.ThrowIfCancellationRequested();
            if (!current() || !Permitted()) return null;
            checkedOrderPeople = people;
            return await Context.Api.ListPaymentMethodsAsync(Context.LedgerId, token);
        }, payments =>
        {
            if (payments is null) return;
            var people = checkedOrderPeople!;
            ApplyLists(people, payments);
            if (!IsOrdering) return;

            orderDenied |= !people.People.Any(p => p.PersonId == OrderOwner) ||
                !payments.OwnerOrderRevisions.Any(o => o.OwnerPersonId == OrderOwner);
            OrderNoticeInformational = !orderDenied;
            OrderNotice = orderDenied
                ? "所有者は一覧にありません。未保存の並び順は残していますが、保存できません。"
                : "一覧を再取得しました。未保存の並び順は保存されていません。";
        }, OrderReadFailed, token);
        NotifyState();
    }
}
