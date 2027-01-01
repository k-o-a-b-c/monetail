using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Monetail.WinUI.Smoke;

// 401前後の合成入力だけを観測する。イベント内で待機・フォーカス操作・ファイル書込はしない。
internal sealed class RecoverySelectionTrace : IDisposable
{
    private readonly string path;
    private readonly FrameworkElement root;
    private readonly TextBox field;
    private readonly Control host;
    private readonly Func<string> state;
    private readonly List<string> events = [];

    internal RecoverySelectionTrace(string output, FrameworkElement root, TextBox field, Control host, Func<string> state)
    {
        path = Path.Combine(output, $"{field.Name}-401.txt");
        this.root = root;
        this.field = field;
        this.host = host;
        this.state = state;
        field.GotFocus += GotFocus;
        field.LostFocus += LostFocus;
        field.SelectionChanged += SelectionChanged;
        field.TextChanged += TextChanged;
        host.IsEnabledChanged += EnabledChanged;
        if (host is ContentDialog dialog)
            dialog.Opened += Opened;
        Record("start");
    }

    internal void Record(string phase)
    {
        var focused = FocusManager.GetFocusedElement(root.XamlRoot) as FrameworkElement;
        events.Add($"{events.Count}: {phase}; focus={focused?.GetType().Name}:{focused?.Name}; enabled={host.IsEnabled}/{field.IsEnabled}; " +
            $"text='{field.Text}'; selection={field.SelectionStart}/{field.SelectionLength}; {state()}");
    }

    private void GotFocus(object sender, RoutedEventArgs args) => Record("GotFocus");
    private void LostFocus(object sender, RoutedEventArgs args) => Record("LostFocus");
    private void SelectionChanged(object sender, RoutedEventArgs args) => Record("SelectionChanged");
    private void TextChanged(object sender, TextChangedEventArgs args) => Record("TextChanged");
    private void EnabledChanged(object sender, DependencyPropertyChangedEventArgs args) => Record("IsEnabledChanged");
    private void Opened(ContentDialog sender, ContentDialogOpenedEventArgs args) => Record("Opened");

    public void Dispose()
    {
        field.GotFocus -= GotFocus;
        field.LostFocus -= LostFocus;
        field.SelectionChanged -= SelectionChanged;
        field.TextChanged -= TextChanged;
        host.IsEnabledChanged -= EnabledChanged;
        if (host is ContentDialog dialog)
            dialog.Opened -= Opened;
        Record("end");
        // WinExeの標準エラーのコードページに依存せず、日本語の未確定入力もUTF-8で保存する。
        File.WriteAllLines(path, events);
    }
}
