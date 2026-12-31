using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace Monetail.WinUI.Input;

/// <summary>標準のTab順とIMEを保ち、単一行入力のEnterだけを次のフォーカスへ変える。</summary>
internal sealed class FormKeyboard
{
    private readonly FrameworkElement root;
    private readonly Func<bool> canSave;
    private readonly Func<Task>? save;
    private readonly HashSet<TextBox> composing = [];
    private bool completingWithEnter;
    // 編集表では項目を選択するのではなく、行内のテキスト入力を通常のフォームとして巡回する。
    private readonly bool editsListRows;

    public FormKeyboard(FrameworkElement root, Button? saveButton, Func<Task>? save, params TextBox[] inputs)
        : this(root, () => saveButton is { IsEnabled: true, Visibility: Visibility.Visible }, save, inputs) { }

    public static FormKeyboard ForPage(FrameworkElement page, Func<bool> canSave, Func<Task> save, params TextBox[] inputs) =>
        new(page, canSave, save, inputs);

    public static FormKeyboard ForInputRows(FrameworkElement page, Func<bool> canSave, Func<Task> save, params TextBox[] inputs) =>
        new(page, canSave, save, inputs, editsListRows: true);

    public static FormKeyboard ForDialog(ContentDialog dialog, Func<Task> save, params TextBox[] inputs) =>
        new(dialog, () => dialog.IsPrimaryButtonEnabled, save, inputs);

    private FormKeyboard(FrameworkElement root, Func<bool> canSave, Func<Task>? save, TextBox[] inputs, bool editsListRows = false)
    {
        this.root = root;
        this.canSave = canSave;
        this.save = save;
        this.editsListRows = editsListRows;
        if (root is ContentDialog || editsListRows) root.PreviewKeyDown += OnKeyDown;
        else root.KeyDown += OnKeyDown;
        root.GotFocus += (_, _) =>
        {
            if (!Down(VirtualKey.Enter) && composing.Count == 0) completingWithEnter = false;
        };
        root.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, args) =>
        {
            if (args.Key == VirtualKey.Enter) completingWithEnter = false;
        }), true);
        foreach (var input in inputs) ObserveInput(input);
    }
    // 共有パネルは記録Pageより長寿命。仮想化で外れた入力を一覧で保持しない。
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBox, object> observed = new();
    internal void ObserveInput(TextBox input)
    {
        if (!observed.TryAdd(input, this)) return;
        input.TextCompositionStarted += (_, _) => composing.Add(input);
        input.TextCompositionEnded += (_, _) =>
        {
            composing.Remove(input);
            completingWithEnter |= Down(VirtualKey.Enter);
        };
        input.LostFocus += (_, _) => composing.Remove(input);
    }

    public bool IsComposing => composing.Count != 0 || completingWithEnter;

    private async void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Handled || args.Key != VirtualKey.Enter) return;
        var operation = HandleEnter(Down(VirtualKey.Control), Down(VirtualKey.Shift), Down(VirtualKey.Menu));
        if (operation is null) return;
        args.Handled = true;
        await operation;
    }

    internal Task? HandleEnter(bool control, bool shift, bool alt = false)
    {
        if (alt || IsComposing || root.XamlRoot is null) return null;
        var focused = FocusManager.GetFocusedElement(root.XamlRoot) as DependencyObject;
        if (!Within(focused, root) || OpenCombo(root)) return null;
        var input = Ancestor<TextBox>(focused);
        var combo = Ancestor<ComboBox>(focused);
        if (input is { AcceptsReturn: true } || Ancestor<RichEditBox>(focused) is not null || combo is { IsDropDownOpen: true })
            return null;
        if (control && editsListRows)
        {
            // 表のどの行・ボタンでも、領域の保存だけを実行する。無効時は通常Enterに流さない。
            return canSave() && save is not null ? save() : Task.CompletedTask;
        }
        if (Ancestor<ListViewBase>(focused) is not null)
        {
            // 通常一覧と編集表の行ボタンの通常Enterは標準操作に任せる。
            if (!editsListRows || input is not { IsReadOnly: false })
                return null;
        }
        if (control)
            return canSave() && save is not null ? save() : null;
        // ボタンや一覧上のEnterは、各コントロールの標準操作に任せる。
        if (input is null && combo is null) return null;
        // WinUI 3のNext/PreviousではWindowのContentを指定する。モーダルの移動範囲は標準のTabスコープに従う。
        FocusManager.TryMoveFocus(shift ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next,
            new FindNextElementOptions { SearchRoot = root.XamlRoot.Content });
        return Task.CompletedTask;
    }

    private static T? Ancestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T found) return found;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private static bool Within(DependencyObject? current, DependencyObject root)
    {
        while (current is not null)
        {
            if (ReferenceEquals(current, root)) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private static bool OpenCombo(DependencyObject current)
    {
        if (current is ComboBox { IsDropDownOpen: true }) return true;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(current); index++)
            if (OpenCombo(VisualTreeHelper.GetChild(current, index))) return true;
        return false;
    }

    private static bool Down(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;
}
