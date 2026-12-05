using Hexa.Models;
using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace Hexa;

// タブの右クリックメニュー (複製・他のタブを閉じる・パスのコピー・固定)、閉じたタブを開き直す (Ctrl+Shift+T)、
// 中クリックで新しいタブに開く。タブの組は全ウィンドウ共通なので、どれも全モニターのウィンドウに反映される。
public sealed partial class MainWindow
{
    void TabItem_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        if (sender is not TabViewItem { Tag: TabState tab } item) return;
        var menu = BuildTabMenu(tab);
        var options = new FlyoutShowOptions();
        if (e.TryGetPosition(item, out var point)) options.Position = point;
        menu.ShowAt(item, options);
    }

    MenuFlyout BuildTabMenu(TabState tab)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem("新しいタブ", "", () => NewTab(), "Ctrl+T"));
        menu.Items.Add(MenuItem("タブを複製", "", () => DuplicateTab(tab)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(tab.IsPinned
            ? MenuItem("タブの固定を外す", "", () => _tabs.SetPinned(tab, false))
            : MenuItem("タブを固定", "", () => _tabs.SetPinned(tab, true)));
        var paths = tab.Panes.Where(p => !p.IsVirtual).Select(p => p.CurrentPath).ToList();
        if (paths.Count > 0) menu.Items.Add(MenuItem("パスのコピー", "", () => CopyPaths(paths)));
        menu.Items.Add(new MenuFlyoutSeparator());

        var close = MenuItem("タブを閉じる", "", () => CloseTab(tab), "Ctrl+W");
        close.IsEnabled = !tab.IsPinned && _tabs.Tabs.Count > 1;
        menu.Items.Add(close);
        var others = _tabs.Tabs.Where(t => t != tab && !t.IsPinned).ToList();
        var closeOthers = MenuItem("他のタブを閉じる", "", () => CloseTabs(others));
        closeOthers.IsEnabled = others.Count > 0;
        menu.Items.Add(closeOthers);
        int index = _tabs.Tabs.ToList().IndexOf(tab);
        var right = _tabs.Tabs.Skip(index + 1).Where(t => !t.IsPinned).ToList();
        var closeRight = MenuItem("右側のタブを閉じる", "", () => CloseTabs(right));
        closeRight.IsEnabled = right.Count > 0;
        menu.Items.Add(closeRight);
        var reopen = MenuItem("閉じたタブを開き直す", "", ReopenClosedTab, "Ctrl+Shift+T");
        reopen.IsEnabled = _tabs.CanReopenClosed;
        menu.Items.Add(reopen);
        return menu;
    }

    /// <summary>固定したタブは閉じない。</summary>
    void CloseTabs(IEnumerable<TabState> tabs)
    {
        foreach (var tab in tabs.Where(t => !t.IsPinned).ToList()) _tabs.Remove(tab);
    }

    async void DuplicateTab(TabState tab)
    {
        var created = await _tabs.DuplicateAsync(tab);
        SwitchTo(created);
    }

    /// <summary>Ctrl+Shift+T。最後に閉じたタブを、区画の並びごと開き直して選ぶ (全ウィンドウに戻る)。</summary>
    async void ReopenClosedTab()
    {
        if (await _tabs.ReopenClosedAsync() is { } tab) SwitchTo(tab);
    }

    void TabSet_TabChanged(object? sender, TabState tab)
    {
        if (FindTabItem(tab) is TabViewItem item) UpdateTabItem(item, tab, force: true);
        UpdateTabClosable();
    }

    // ---- 中クリックで新しいタブに開く ----

    /// <summary>一覧の行の中クリック: フォルダー (とフォルダーへのショートカット) を、裏の新しいタブで開く。</summary>
    async void FileList_PointerPressedForMiddle(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not UIElement element || !e.GetCurrentPoint(element).Properties.IsMiddleButtonPressed) return;
        if (FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.Content is not FileEntry entry) return;
        e.Handled = true;
        if (entry.IsRecycled) return;
        string? folder = await Task.Run(() => FolderTarget(entry));
        if (folder is not null) NewTab(folder, activate: false);
    }

    /// <summary>左側の項目の中クリック: 裏の新しいタブで開く。</summary>
    void Sidebar_PointerPressedForMiddle(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not UIElement element || !e.GetCurrentPoint(element).Properties.IsMiddleButtonPressed) return;
        if (FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.Content is not SidebarItem item) return;
        e.Handled = true;
        NewTab(item.Path, activate: false);
    }

    // ---- 外から開く ----

    /// <summary>外 (Explorer の「Hexa で開く」・コマンドライン) から渡されたパスを、新しいタブで開いて選ぶ。</summary>
    public void OpenPathInNewTab(string path) => NewTab(path);

    /// <summary>ウィンドウのアイコン (タスク バー・Alt+Tab)。</summary>
    internal static void SetAppIcon(Microsoft.UI.Windowing.AppWindow window)
    {
        string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Hexa.ico");
        if (File.Exists(icon)) window.SetIcon(icon);
    }
}
