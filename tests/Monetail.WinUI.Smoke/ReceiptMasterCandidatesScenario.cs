using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Receipts;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckReceiptMasterCandidates()
    {
        await CheckReceiptMasterCandidates(existing: false);
        await CheckReceiptMasterCandidates(existing: true);
    }

    private async Task CheckReceiptMasterCandidates(bool existing)
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var server = new ReceiptRecoveryServer(fixture);
        var methods = server.Payments;
        var categories = server.Categories;
        var today = methods.Today;
        var last = today.AddDays(1);
        methods.Role = existing ? "Admin" : "Editor";
        methods.Rows[0] = methods.Rows[0] with { ValidFrom = today, ValidTo = last };
        categories.Rows[0] = categories.Rows[0] with { ValidFrom = today, ValidTo = last };
        var people = methods.People();
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(people with
        {
            People = people.People.Select(p => p.PersonId == methods.Mine ? p with { ValidTo = last } :
                p.PersonId == methods.Other ? p with { ValidTo = today } : p).ToArray()
        }));
        if (existing)
        {
            var handle = fixture.ReceiptsHandler!;
            fixture.ReceiptsHandler = (request, ct) =>
                request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/receipts", StringComparison.Ordinal)
                    ? Task.FromResult(PaymentServer.Json(new ReceiptListInfo([new(server.Id, today.ToDateTime(TimeOnly.MinValue),
                        "既存", null, methods.ActiveId, 100, null, false)], null)))
                    : handle(request, ct);
        }
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        if (existing)
        {
            var list = Find<ListView>(root, "ReceiptList");
            list.SelectedIndex = 0;
            await DoubleClickRecordRow(root, "ReceiptList");
        }
        else
            await InvokeAsync(() => Find<Button>(root, "NewReceiptButton"));
        await Wait(() => ReceiptEditing is not null && Find<Button>(root, "ReceiptBack").IsLoaded);
        var editor = ReceiptEditing!;
        var requests = fixture.Requests.Count;
        var pay = Find<ComboBox>(root, "ReceiptEditorPayment");
        var choices = Find<ComboBox>(root, "ReceiptCategoryChoice");
        var day = Find<TextBox>(root, "ReceiptDate");
        static Guid?[] Ids(ComboBox combo) => combo.Items.OfType<ReceiptPaymentChoice>().Select(x => x.Id).ToArray();
        var active = methods.ActiveId;
        var category = categories.Rows[0].CategoryId;
        var unlimited = categories.Rows[1].CategoryId;
        var future = categories.Rows[3].CategoryId;
        var groupList = Find<ListView>(root, "ReceiptCategories");
        var notice = Find<TextBlock>(root, "ReceiptPaymentWarning");
        Check(Ids(pay).SequenceEqual(existing ? new Guid?[] { active, methods.OtherActiveId } : [active]) &&
            Ids(choices).SequenceEqual(existing ? new Guid?[] { unlimited } : [category, unlimited]),
            $"{methods.Role}：開始日は本人優先の権限内支払方法・有効未追加科目だけをマスタ順に表示");
        if (!existing)
        {
            pay.SelectedItem = pay.Items.OfType<ReceiptPaymentChoice>().Single(p => p.Id == active);
            choices.SelectedItem = choices.Items.OfType<ReceiptPaymentChoice>().Single(c => c.Id == category);
            await InvokeAsync(() => Find<Button>(root, "ReceiptCategoryAdd"));
        }
        else
        {
            ReceiptView.ActivateReceiptCategory(editor.Groups.Single().Key);
            await Wait(() => editor.SelectedGroup is not null);
            Find<ListView>(root, "ReceiptDetailsList").SelectedIndex = 0;
        }
        await Wait(() => editor.SelectedGroup is not null && (!existing || editor.SelectedDetailKey is not null));
        var group = editor.SelectedGroup!;
        var detailKey = editor.SelectedDetailKey;
        var peoplePanel = Find<StackPanel>(root, "ReceiptDetailPeople");
        CheckBox[] People() => peoplePanel.Children.OfType<CheckBox>().ToArray();
        CheckBox Mine() => People().Single(box => Equals(box.Tag, methods.Mine));
        if (!existing) Mine().IsChecked = true;
        var memo = Find<TextBox>(root, "ReceiptCategoryMemo");
        memo.Text = "保持するメモ";
        Check(People().Select(p => (Guid)p.Tag).SequenceEqual(new[] { methods.Mine, methods.Other, methods.Empty }) &&
            Mine().IsChecked == true && Ids(choices).SequenceEqual(new Guid?[] { unlimited }),
            "対象人物は本人先頭、追加済み科目は二重に選択できない");
        async Task Move(DateOnly value)
        {
            day.Text = value.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
            await Wait(() => editor.Header.TransactionAt is DateTime date && DateOnly.FromDateTime(date) == value);
        }
        await Move(last);
        Check(Ids(pay).SequenceEqual(new Guid?[] { active }) && notice.Visibility == Visibility.Collapsed &&
            Ids(choices).SequenceEqual(new Guid?[] { unlimited, future }) &&
            People().Select(p => (Guid)p.Tag).SequenceEqual(new[] { methods.Mine, methods.Empty }),
            "終了日を含み、支払方法自体が有効でも所有人物の期間外なら候補に含めない");
        await Move(last.AddDays(1));
        bool MarkedCategory() => groupList.Items.OfType<ReceiptCategoryRow>().Single().Name.Contains("要修正");
        Check(editor.Header.PaymentMethodId == active && (pay.SelectedItem as ReceiptPaymentChoice)?.Id == active &&
            notice.Visibility == Visibility.Visible && notice.Text.Contains("要再選択") && MarkedCategory() && memo.Text == "保持するメモ" &&
            editor.SelectedGroupKey == group.Key && editor.SelectedDetailKey == detailKey &&
            Mine().IsChecked == true && Mine().IsEnabled && Mine().Content.ToString()!.Contains("要再選択"),
            "期間外の支払・既追加科目・選択人物に警告し、選択・メモ・明細を保持する");
        await Move(today);
        Check(notice.Visibility == Visibility.Collapsed && !MarkedCategory() && Mine().IsChecked == true &&
            !Mine().Content.ToString()!.Contains("要再選択"), "取引日を戻すだけで各警告が消え、選択は維持される");
        await Move(last.AddDays(1));
        Mine().IsChecked = false;
        await Wait(() => !People().Any(p => Equals(p.Tag, methods.Mine) && p.IsEnabled));
        Check(ReceiptView.ViewModel!.DetailInput is { } input && !input.Values.PersonIds.Contains(methods.Mine) &&
            (!existing || group.Details.Single().Values.PersonIds.SequenceEqual(new[] { methods.Mine })),
            "不適合人物をフォームで解除しても、再度選ぶことはできず、反映前の保存済み明細は変えない");
        Check(fixture.Requests.Count == requests && server.Writes == 0 && server.Details == (existing ? 1 : 0) &&
            !Find<Button>(root, existing ? "ReceiptUpdate" : "ReceiptRegister").IsEnabled,
            "候補の絞り込み・警告・解除はキャッシュだけで完了し、追加GETもレシート書込も発生しない");
    }
}
