using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Monetail.WinUI.Smoke;

// 非同期応答や認証復帰から生成されるダイアログも、入力やポーリングより前に観測する。
public sealed class SmokeDialogEvents : DependencyObject
{
    public static readonly DependencyProperty TrackProperty = DependencyProperty.RegisterAttached(
        "Track", typeof(bool), typeof(SmokeDialogEvents), new PropertyMetadata(false, (item, args) =>
        {
            if (args.NewValue is true && item is ContentDialog dialog) App.TrackDialog(dialog);
        }));
    public static bool GetTrack(DependencyObject item) => (bool)item.GetValue(TrackProperty);
    public static void SetTrack(DependencyObject item, bool value) => item.SetValue(TrackProperty, value);
}
