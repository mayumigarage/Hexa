using Hexa.Models;
using Hexa.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace Hexa;

// マウスで囲んで複数選択する (Explorer の範囲選択)。
// 何もない所から始める。詳細表示では行が横幅いっぱいにあるので、行の名前より右の空きからも始められる。
// 名前やアイコンの上から動かしたときは、これまでどおりドラッグ&ドロップになる。
public sealed partial class MainWindow
{
    /// <summary>押した位置 (一覧の中の座標) と、そのときの縦のスクロール位置。押していなければ null。</summary>
    Point? _marqueeStart;
    double _marqueeStartOffset;
    bool _marqueeFromBlank;
    bool _marqueeActive;
    HashSet<FileEntry> _marqueeBase = [];

    void InitializeMarquee(ListView list)
    {
        list.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Marquee_PointerPressed), true);
        list.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(Marquee_PointerMoved), true);
        list.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Marquee_PointerReleased), true);
        list.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => EndMarquee()), true);
    }

    /// <summary>範囲選択の枠 (選んでいる区画のもの)。</summary>
    Border MarqueeRect => _pane.Control.Marquee;

    /// <summary>範囲選択を始められる位置で押された (この間は、行のドラッグ&ドロップを始めない)。</summary>
    bool IsMarqueePending => _marqueeStart is not null;

    void Marquee_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        EndMarquee();
        Use(sender);
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        var point = e.GetCurrentPoint(FileList);
        if (!point.Properties.IsLeftButtonPressed) return;
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<ScrollBar>(source) is not null) return;

        var container = FindAncestor<ListViewItem>(source);
        if (container is not null)
        {
            // アイコン表示では項目の上からは始めない。詳細表示では、名前より右の空きからだけ始める。
            if (_pane.Mode != ViewMode.Details) return;
            if (FileList.ItemFromContainer(container) is not FileEntry entry) return;
            if (e.GetCurrentPoint(container).Position.X <= NameRightEdge(container, entry) + 8) return;
        }

        _marqueeStart = point.Position;
        _marqueeStartOffset = FindScrollViewer(FileList)?.VerticalOffset ?? 0;
        _marqueeFromBlank = container is null;
    }

    void Marquee_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_marqueeStart is not Point start || !ReferenceEquals(sender, FileList)) return;
        var point = e.GetCurrentPoint(FileList);
        if (!point.Properties.IsLeftButtonPressed)
        {
            EndMarquee();
            return;
        }

        var position = point.Position;
        if (!_marqueeActive)
        {
            if (Math.Abs(position.X - start.X) < 4 && Math.Abs(position.Y - start.Y) < 4) return;
            _marqueeActive = true;
            FileList.CapturePointer(e.Pointer);
            // Ctrl を押していれば今の選択に足す。押していなければ選び直す。
            _marqueeBase = IsDown(VirtualKey.Control) ? SelectedEntries().ToHashSet() : [];
            if (_marqueeBase.Count == 0) FileList.SelectedItems.Clear();
            MarqueeRect.Visibility = Visibility.Visible;
        }
        e.Handled = true;

        // 端に近づいたら、その方向へスクロールする
        var viewer = FindScrollViewer(FileList);
        if (viewer is not null)
        {
            double edge = 24;
            if (position.Y < edge) viewer.ChangeView(null, Math.Max(0, viewer.VerticalOffset - 24), null, true);
            else if (position.Y > FileList.ActualHeight - edge) viewer.ChangeView(null, viewer.VerticalOffset + 24, null, true);
        }
        UpdateMarquee(start, position, viewer?.VerticalOffset ?? 0);
    }

    void Marquee_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_marqueeStart is not null && !_marqueeActive && _marqueeFromBlank && !IsDown(VirtualKey.Control) && !IsDown(VirtualKey.Shift))
        {
            // 何もない所をクリックしたら、選択を外す (Explorer と同じ)
            FileList.SelectedItems.Clear();
        }
        if (_marqueeActive) e.Handled = true;
        EndMarquee();
    }

    void EndMarquee()
    {
        if (_marqueeActive) FileList.ReleasePointerCaptures();
        _marqueeStart = null;
        _marqueeActive = false;
        _marqueeBase = [];
        MarqueeRect.Visibility = Visibility.Collapsed;
    }

    void UpdateMarquee(Point start, Point current, double offset)
    {
        // 押した位置は、スクロールした分だけずらす
        var from = new Point(start.X, start.Y - (offset - _marqueeStartOffset));
        var rect = new Rect(
            new Point(Math.Min(from.X, current.X), Math.Min(from.Y, current.Y)),
            new Point(Math.Max(from.X, current.X), Math.Max(from.Y, current.Y)));

        // 見えている範囲に切り詰めて描く
        double top = Math.Max(0, rect.Top), bottom = Math.Min(FileList.ActualHeight, rect.Bottom);
        Canvas.SetLeft(MarqueeRect, Math.Max(0, rect.Left));
        Canvas.SetTop(MarqueeRect, top);
        MarqueeRect.Width = Math.Max(0, Math.Min(FileList.ActualWidth, rect.Right) - Math.Max(0, rect.Left));
        MarqueeRect.Height = Math.Max(0, bottom - top);

        // 作られている行 (見えている付近) だけを調べる。見えなくなった行の選択はそのまま残す。
        if (FileList.ItemsPanelRoot is not Panel panel) return;
        foreach (var child in panel.Children)
        {
            if (child is not ListViewItem container || FileList.ItemFromContainer(container) is not FileEntry entry) continue;
            var bounds = container.TransformToVisual(FileList).TransformBounds(new Rect(0, 0, container.ActualWidth, container.ActualHeight));
            bool hit = RectsIntersect(bounds, rect);
            bool want = hit || _marqueeBase.Contains(entry);
            bool selected = FileList.SelectedItems.Contains(entry);
            if (want && !selected) FileList.SelectedItems.Add(entry);
            else if (!want && selected) FileList.SelectedItems.Remove(entry);
        }
    }

    static bool RectsIntersect(Rect a, Rect b) =>
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    /// <summary>行の中で、名前の文字の右端 (行の左端からの距離)。</summary>
    static double NameRightEdge(ListViewItem container, FileEntry entry)
    {
        foreach (var text in Descendants<TextBlock>(container))
        {
            if (text.Text != entry.Name) continue;
            var bounds = text.TransformToVisual(container).TransformBounds(new Rect(0, 0, text.ActualWidth, text.ActualHeight));
            return bounds.Right;
        }
        return 0;
    }

    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
