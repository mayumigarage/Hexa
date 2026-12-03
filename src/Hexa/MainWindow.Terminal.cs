using Hexa.Controls;
using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Hexa;

// ウィンドウの下部に組み込むターミナル。開閉はウィンドウごと。高さは境目のドラッグで変えられ、全ウィンドウで覚える。
public sealed partial class MainWindow
{
    const double MinTerminalHeight = 100;

    TerminalView? _terminal;
    bool _resizingTerminal;
    double _resizeStartY;
    double _resizeStartHeight;

    bool IsTerminalOpen => TerminalHost.Visibility == Visibility.Visible;

    void ToggleTerminal() => SetTerminalOpen(!IsTerminalOpen);

    void SetTerminalOpen(bool open)
    {
        TerminalButton.IsChecked = open;
        if (open)
        {
            if (_terminal is null)
            {
                _terminal = new TerminalView { CurrentFolder = () => _nav.IsComputer ? null : _nav.CurrentPath };
                _terminal.CloseRequested += (_, _) => SetTerminalOpen(false);
                TerminalHost.Child = _terminal;
            }
            TerminalRow.Height = new GridLength(ClampTerminalHeight(SettingsStore.Current.TerminalHeight));
            TerminalSplitter.Visibility = Visibility.Visible;
            TerminalHost.Visibility = Visibility.Visible;
            _terminal.Activate();
        }
        else
        {
            if (!IsTerminalOpen) return;
            TerminalRow.Height = new GridLength(0);
            TerminalSplitter.Visibility = Visibility.Collapsed;
            TerminalHost.Visibility = Visibility.Collapsed;
            FileList.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>右クリックの「ターミナルで開く」。開いて、今のフォルダーへ cd する。</summary>
    void OpenTerminalHere()
    {
        bool started = _terminal is not null;
        SetTerminalOpen(true);
        if (started && !_nav.IsComputer) _terminal!.ChangeDirectory(_nav.CurrentPath);
    }

    void TerminalButton_Click(object sender, RoutedEventArgs e) => SetTerminalOpen(TerminalButton.IsChecked == true);

    double ClampTerminalHeight(double height)
    {
        double available = FilePane.ActualHeight > 0 ? FilePane.ActualHeight - 160 : 600;
        return Math.Clamp(height, MinTerminalHeight, Math.Max(MinTerminalHeight, available));
    }

    // ---- 境目のドラッグ ----

    void TerminalSplitter_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _resizingTerminal = TerminalSplitter.CapturePointer(e.Pointer);
        _resizeStartY = e.GetCurrentPoint(FilePane).Position.Y;
        _resizeStartHeight = TerminalRow.ActualHeight;
        e.Handled = true;
    }

    void TerminalSplitter_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_resizingTerminal) return;
        double y = e.GetCurrentPoint(FilePane).Position.Y;
        TerminalRow.Height = new GridLength(ClampTerminalHeight(_resizeStartHeight - (y - _resizeStartY)));
        e.Handled = true;
    }

    void TerminalSplitter_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        TerminalSplitter.ReleasePointerCapture(e.Pointer);
        EndTerminalResize();
    }

    void TerminalSplitter_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => EndTerminalResize();

    void EndTerminalResize()
    {
        if (!_resizingTerminal) return;
        _resizingTerminal = false;
        SettingsStore.Current.TerminalHeight = TerminalRow.ActualHeight;
        SettingsStore.Save();
    }
}
