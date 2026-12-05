using Hexa.Models;
using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hexa;

// サブフォルダーまで名前で探す。絞り込みの欄の文字で、開いているフォルダーの下を探し、結果を「「…」の検索結果」の場所として出す。
// 結果の場所は履歴に入るので、戻る (Alt+←) で元のフォルダーへ戻れる。上へ (Alt+↑) は探したフォルダーへ。
public sealed partial class MainWindow
{
    void SubSearchButton_Click(object sender, RoutedEventArgs e) => SearchSubfolders();

    /// <summary>絞り込みの欄の文字で、開いているフォルダー (検索結果なら、探したフォルダー) の下を探す。</summary>
    async void SearchSubfolders()
    {
        string query = SearchBox.Text.Trim();
        if (query.Length == 0) return;
        var nav = _nav;
        string root = nav.IsSearch ? nav.SearchRoot : nav.CurrentPath;
        if (nav.IsVirtual && !nav.IsSearch) return;

        StatusText.Text = $"「{query}」を {root} の下から探しています…";
        if (await nav.NavigateAsync(NavigationState.SearchPath(root, query)) && nav == _nav)
        {
            FileList.Focus(FocusState.Keyboard);
        }
        else if (nav == _nav)
        {
            UpdateStatus();
        }
    }

    /// <summary>検索結果を出したら、絞り込みの欄に探した文字を残す (続けて文字を変え、Ctrl+Enter で探し直せる)。</summary>
    void KeepSearchQuery(PaneView pv)
    {
        if (!pv.Nav.IsSearch) return;
        pv.Filter = NameFilter.Create(pv.Nav.SearchQuery);
        if (pv == _pane) SyncSearchBox();
    }

    /// <summary>検索結果の何もない所の右クリック。</summary>
    MenuFlyout BuildSearchMenu()
    {
        var menu = new MenuFlyout();
        var viewMenu = new MenuFlyoutSubItem { Text = "表示", Icon = new FontIcon { Glyph = "" } };
        foreach (var item in ViewModeItems()) viewMenu.Items.Add(item);
        menu.Items.Add(viewMenu);
        var groupMenu = new MenuFlyoutSubItem { Text = "グループ化", Icon = new FontIcon { Glyph = "" } };
        foreach (var item in GroupItems()) groupMenu.Items.Add(item);
        menu.Items.Add(groupMenu);
        menu.Items.Add(MenuItem("もう一度探す", "", Refresh, "F5"));
        menu.Items.Add(new MenuFlyoutSeparator());
        string root = _nav.SearchRoot;
        menu.Items.Add(MenuItem("探したフォルダーに戻る", "", () => _ = _nav.GoUpAsync(), "Alt+↑"));
        menu.Items.Add(CopyPathItem(() => [root]));
        return menu;
    }

    /// <summary>検索結果の項目の「ファイルの場所を開く」: 見つかったフォルダーを開いて、その項目を選ぶ。</summary>
    async void OpenFileLocation(FileEntry entry)
    {
        string? folder = Path.GetDirectoryName(entry.FullPath);
        if (folder is null) return;
        await _nav.NavigateAndSelectAsync(folder, entry.FullPath);
    }
}
