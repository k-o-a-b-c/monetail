using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.UI.ViewManagement;

namespace Monetail.WinUI.Views.Workspace;

public sealed partial class RecordHomePage
{
    private HomeLayoutSettings? layout;
    private (double Top, double Left) preferred;
    private UISettings? uiSettings;
    private double textScale;
    private OverlappedPresenter? limitedPresenter;
    private (int? Width, int? Height) previousMinimum;

    internal void ConfigureLayout(HomeLayoutSettings settings)
    {
        layout = settings;
        preferred = settings.Read();
        HomeHeightBoundary.SetDirection(true);
        HomeWidthBoundary.SetDirection(false);
        HomeHeightBoundary.Committed += SaveHeight;
        HomeWidthBoundary.Committed += SaveWidth;
        HomeHeightBoundary.ValueChanged += SizeCards;
        HomeWidthBoundary.ValueChanged += SizeCards;
        Loaded += LayoutLoaded;
        Unloaded += LayoutUnloaded;
        if (IsLoaded)
            AttachLayout();
    }

    private XamlRoot? layoutRoot;

    private void LayoutLoaded(object sender, RoutedEventArgs args) => AttachLayout();

    private void AttachLayout()
    {
        if (layout is null || layoutRoot is not null || XamlRoot is not { } root)
            return;
        layoutRoot = root;
        uiSettings = new UISettings();
        uiSettings.TextScaleFactorChanged += TextScaleChanged;
        textScale = Math.Max(1, uiSettings.TextScaleFactor);
        root.Changed += RootLayoutChanged;
        UpdateLayoutBounds();
    }

    private void TextScaleChanged(UISettings sender, object args) =>
        QueueTextScaleChange(sender, () => sender.TextScaleFactor);

    private void QueueTextScaleChange(UISettings source, Func<double> readScale)
    {
        // OS通知はUIスレッドとは限らない。倍率は処理時に読み、旧表示からの遅着通知は捨てる。
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(uiSettings, source))
                return;
            textScale = Math.Max(1, readScale());
            UpdateLayoutBounds();
        });
    }

    private void RootLayoutChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateLayoutBounds();
    private void LayoutSizeChanged(object sender, SizeChangedEventArgs args) => UpdateLayoutBounds();

    private void UpdateLayoutBounds()
    {
        if (layoutRoot is not { } root || RecordContent.ActualWidth <= 0 || RecordContent.ActualHeight <= 0)
            return;
        var scale = root.RasterizationScale;
        // DIPで見出し・登録操作・列見出し・標準行1件の余地を確保。文字拡大でも下限を縮めない。
        var cardHeight = Math.Ceiling(172 * textScale);
        var leftWidth = Math.Ceiling(216 * textScale);
        var rightWidth = Math.Ceiling(192 * textScale);
        var dividerHeight = RecordContent.RowDefinitions[1].Height.Value;
        var dividerWidth = RecordContent.ColumnDefinitions[1].Width.Value;
        HomeHeightBoundary.MeasureRange(RecordContent.ActualHeight - dividerHeight, cardHeight, cardHeight, preferred.Top);
        HomeWidthBoundary.MeasureRange(RecordContent.ActualWidth - dividerWidth, leftWidth, rightWidth, preferred.Left);
        if (AppWindow.GetFromWindowId(root.ContentIslandEnvironment.AppWindowId) is not { Presenter: OverlappedPresenter presenter } window)
            return;
        if (limitedPresenter is null)
        {
            limitedPresenter = presenter;
            previousMinimum = (presenter.PreferredMinimumWidth, presenter.PreferredMinimumHeight);
        }
        // 枠・共通ヘッダー・フィルター等の実測分を含め、標準Presenterには物理ピクセルで指定する。
        var width = Math.Max(previousMinimum.Width ?? 0, window.Size.Width - window.ClientSize.Width +
            (int)Math.Ceiling((root.Size.Width - RecordContent.ActualWidth + leftWidth + dividerWidth + rightWidth) * scale));
        var height = Math.Max(previousMinimum.Height ?? 0, window.Size.Height - window.ClientSize.Height +
            (int)Math.Ceiling((root.Size.Height - RecordContent.ActualHeight + 2 * cardHeight + dividerHeight) * scale));
        if (presenter.PreferredMinimumWidth != width)
            presenter.PreferredMinimumWidth = width;
        if (presenter.PreferredMinimumHeight != height)
            presenter.PreferredMinimumHeight = height;
    }

    private void SizeCards(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (ReferenceEquals(sender, HomeHeightBoundary))
        {
            ReceiptRow.Height = new(args.NewValue, GridUnitType.Star);
            BottomRow.Height = new(1 - args.NewValue, GridUnitType.Star);
        }
        else
        {
            TransferColumn.Width = new(args.NewValue, GridUnitType.Star);
            BalanceColumn.Width = new(1 - args.NewValue, GridUnitType.Star);
        }
    }

    private void SaveHeight(double ratio) => SaveLayout(true, ratio);
    private void SaveWidth(double ratio) => SaveLayout(false, ratio);

    private void SaveLayout(bool height, double ratio)
    {
        if (layout is null)
            return;
        if (height)
            preferred.Top = ratio;
        else
            preferred.Left = ratio;
        try
        {
            layout.Save(height, ratio);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Failed?.Invoke(this, "表示レイアウトを保存できませんでした。", null);
        }
    }

    private void LayoutUnloaded(object sender, RoutedEventArgs args) => DetachLayout();

    private void DetachLayout()
    {
        if (uiSettings is not null)
            uiSettings.TextScaleFactorChanged -= TextScaleChanged;
        uiSettings = null;
        if (layoutRoot is not null)
            layoutRoot.Changed -= RootLayoutChanged;
        layoutRoot = null;
        if (limitedPresenter is not null)
        {
            limitedPresenter.PreferredMinimumWidth = previousMinimum.Width;
            limitedPresenter.PreferredMinimumHeight = previousMinimum.Height;
            limitedPresenter = null;
        }
    }

    private void ReleaseLayout()
    {
        layout = null;
        DetachLayout();
        Loaded -= LayoutLoaded;
        Unloaded -= LayoutUnloaded;
        HomeHeightBoundary.Committed -= SaveHeight;
        HomeWidthBoundary.Committed -= SaveWidth;
        HomeHeightBoundary.ValueChanged -= SizeCards;
        HomeWidthBoundary.ValueChanged -= SizeCards;
    }
}
