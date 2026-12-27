using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckMissingPaymentOrderOwner(bool returnToList)
    {
        using var fixture = new SyntheticConnection(saved: true);
        var server = new PaymentServer();
        var root = await OpenPaymentsWindow(fixture, server);
        await OpenOrderFor(root, server.Other);
        var order = Find<ListView>(root, "PaymentOrderList");
        order.SelectedIndex = 0;
        await InvokeAsync(() => Find<Button>(root, "MovePaymentDownButton"));
        var draft = order.Items.Cast<PaymentRow>().Select(r => r.Payment.PaymentMethodId).ToArray();
        var people = server.People();
        var remaining = people.People.Where(p => p.PersonId != server.Other).ToArray();
        var payments = new PaymentMethodsInfo(server.Rows.Where(p => p.OwnerPersonId != server.Other).ToArray(),
            remaining.Select(p => new PaymentOwnerOrderInfo(p.PersonId, Guid.NewGuid())).ToArray());
        var calls = new List<string>();
        var methodReads = 0;
        fixture.PeopleHandler = (_, _) =>
        {
            calls.Add("人物");
            return Task.FromResult(PaymentServer.Json(people with { People = remaining }));
        };
        fixture.PaymentsHandler = (request, _) =>
        {
            if (request.Method == HttpMethod.Put)
            {
                calls.Add("保存");
                return Task.FromResult(NotFoundProblem());
            }
            if (request.Method != HttpMethod.Get) throw new InvalidOperationException("復旧はGETのみです。");
            calls.Add("支払方法");
            return Task.FromResult(++methodReads == 1 ? new HttpResponseMessage(HttpStatusCode.BadGateway) : PaymentServer.Json(payments));
        };
        await InvokeAsync(() => Find<Button>(root, "SavePaymentOrderButton"));
        await Wait(() => Visible(root, "RetryPaymentOrderRead") && Find<Button>(root, "RetryPaymentOrderRead").IsEnabled);
        Check(!Find<Button>(root, "SavePaymentOrderButton").IsEnabled && !Find<Button>(root, "MovePaymentUpButton").IsEnabled,
            "所有者別順序の再確認が失敗したら旧一覧の保存・移動を停止");
        if (returnToList)
        {
            await InvokeAsync(() => Find<Button>(root, "CancelPaymentOrderButton"));
            await Wait(() => ManagementVisible(root, "RetryMasterListButton") && !ManagementVisible(root, "PaymentOrderContent"));
            await CheckPendingPaymentOwnerActions(root, server);
            await InvokeAsync(() => Find<Button>(root, "RetryMasterListButton"));
            await Wait(() => methodReads == 2 && !ManagementVisible(root, "RetryMasterListButton"));
        }
        else
        {
            await InvokeAsync(() => Find<Button>(root, "RetryPaymentOrderRead"));
            await Wait(() => methodReads == 2 && !Visible(root, "RetryPaymentOrderRead"));
            Check(Find<TextBlock>(root, "PaymentOrderOwner").Text == "母" &&
                order.Items.Cast<PaymentRow>().Select(r => r.Payment.PaymentMethodId).SequenceEqual(draft) &&
                !Find<Button>(root, "SavePaymentOrderButton").IsEnabled,
                "所有人物が消えた後も元の所有者名と未保存順を読み取り専用で保持");
            await InvokeAsync(() => Find<Button>(root, "CancelPaymentOrderButton"));
            await Wait(() => !ManagementVisible(root, "PaymentOrderContent"));
        }
        var list = Find<ListView>(root, "PaymentsList");
        Check(list.Items.Cast<PaymentRow>().Any(r => r.Payment.OwnerPersonId == server.Mine) &&
            !list.Items.Cast<PaymentRow>().Any(r => r.Payment.OwnerPersonId == server.Other) &&
            calls.SequenceEqual(new[] { "保存", "人物", "支払方法", "支払方法" }),
            "閉じると最新一覧へ戻る。再試行は失敗したGETだけで、並び順を再送しない");
    }

    private async Task CheckPendingPaymentOwnerActions(FrameworkElement root, PaymentServer server)
    {
        var list = Find<ListView>(root, "PaymentsList");
        var edit = Find<Button>(root, "EditPaymentButton");
        var delete = Find<Button>(root, "DeletePaymentButton");
        SelectPaymentRow(root, server.ActiveId);
        await Wait(() => edit.IsEnabled && delete.IsEnabled);
        Check(list.SelectedItem is PaymentRow mine && mine.Payment.PaymentMethodId == server.ActiveId,
            "他の所有者の行は編集・削除に使える");
        SelectPaymentRow(root, server.OtherActiveId);
        await Wait(() => !edit.IsEnabled && !delete.IsEnabled);
        Check(list.SelectedItem is PaymentRow other && other.Payment.PaymentMethodId == server.OtherActiveId &&
            !edit.IsEnabled && !delete.IsEnabled, "一覧に残る未確認の所有者の行は、選択しても編集・削除できない");

        await OpenPaymentDialog(root, "AddPaymentButton");
        Find<TextBox>(root, "PaymentName").Text = "未送信";
        ChoosePaymentOwner(root, server.Mine);
        await Wait(() => PaymentDialogFor(root).IsPrimaryButtonEnabled);
        var choice = Find<ComboBox>(root, "PaymentOwnerChoice");
        Check(choice.SelectedItem is PersonRow allowed && allowed.Person.PersonId == server.Mine,
            "他の所有者を選ぶと新規登録できる");
        Check(!choice.Items.Cast<PersonRow>().Any(p => p.Person.PersonId == server.Other),
            "登録先の候補から未確認の所有者だけを除外する");
        await InvokeAsync(() => PaymentFooter(root, false));
        await Wait(() => PaymentEditorClosed(root));
    }
}
