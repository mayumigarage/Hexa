using Hexa.Models;
using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Hexa;

// フォルダーへのクイック移動 (Ctrl+P)。名前の一部を打ち、開いているタブ・ピン留め・最近開いたフォルダー・
// クイック アクセス・ドライブから選んで移る。開いているタブを選んだときは、そのタブ (と区画) に切り替える。
// Enter で今の区画に開き、Ctrl+Enter で新しいタブに開く。
public sealed partial class MainWindow
{
    /// <summary>クイック移動の候補 1 つ。Tab と Pane は、開いているタブの区画のとき。</summary>
    sealed record JumpCandidate(SidebarItem Item, string Source, TabState? Tab = null, NavigationState? Pane = null);

    const int MaxJumpResults = 60;

    List<JumpCandidate> JumpCandidates()
    {
        var list = new List<JumpCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tab in _tabs.Tabs)
        {
            foreach (var pane in tab.Panes)
            {
                if (!seen.Add(pane.CurrentPath)) continue;
                var (glyph, color) = PlaceIcon(pane);
                list.Add(new JumpCandidate(new SidebarItem { Name = pane.DisplayName, Path = pane.CurrentPath, Glyph = glyph, Color = color },
                    "開いているタブ", tab, pane));
            }
        }
        foreach (var path in SettingsStore.Current.Pinned)
        {
            if (seen.Add(path)) list.Add(new JumpCandidate(SidebarItem.Pinned(path), "ピン留め"));
        }
        foreach (var item in SidebarItem.QuickAccess())
        {
            if (seen.Add(item.Path)) list.Add(new JumpCandidate(item, "クイック アクセス"));
        }
        foreach (var path in SettingsStore.Current.RecentFolders)
        {
            if (!seen.Add(path)) continue;
            var pinned = SidebarItem.Pinned(path);
            var recent = new SidebarItem { Name = pinned.Name, Path = path, Glyph = "", Color = FileKinds.FolderColor };
            list.Add(new JumpCandidate(recent, "最近開いたフォルダー"));
        }
        foreach (var drive in _tabs.Drives)
        {
            if (seen.Add(drive.FullPath)) list.Add(new JumpCandidate(SidebarItem.Drive(drive), "ドライブ"));
        }
        if (seen.Add(NavigationState.ComputerPath)) list.Add(new JumpCandidate(SidebarItem.Computer(), "PC"));
        return list;
    }

    /// <summary>打った文字に合う候補 (空白区切りのすべてを、名前かパスに含むもの)。名前に合うものを先に出す。</summary>
    static List<JumpCandidate> FilterJump(List<JumpCandidate> all, string text)
    {
        var words = text.Normalize(System.Text.NormalizationForm.FormKC).ToLowerInvariant()
            .Split([' ', '　'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return all.Take(MaxJumpResults).ToList();
        var scored = new List<(JumpCandidate Candidate, int Score, int Order)>();
        for (int i = 0; i < all.Count; i++)
        {
            var c = all[i];
            string name = c.Item.Name.Normalize(System.Text.NormalizationForm.FormKC).ToLowerInvariant();
            string path = c.Item.Path.ToLowerInvariant();
            if (!words.All(w => name.Contains(w, StringComparison.Ordinal) || path.Contains(w, StringComparison.Ordinal))) continue;
            int score = name.StartsWith(words[0], StringComparison.Ordinal) ? 0
                : words.All(w => name.Contains(w, StringComparison.Ordinal)) ? 1
                : 2;
            scored.Add((c, score, i));
        }
        return scored.OrderBy(s => s.Score).ThenBy(s => s.Order).Take(MaxJumpResults).Select(s => s.Candidate).ToList();
    }

    static ListViewItem JumpRow(JumpCandidate c)
    {
        var grid = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new FontIcon { Glyph = c.Item.Glyph, FontSize = 16, Foreground = new SolidColorBrush(c.Item.Color) });
        var texts = new StackPanel();
        texts.Children.Add(new TextBlock { Text = c.Item.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        string detail = c.Item.Path.Length == 0 ? "PC"
            : NavigationState.TryParseSearch(c.Item.Path, out var root, out _) ? $"{root} の下を検索"
            : c.Item.Path;

        texts.Children.Add(new TextBlock
        {
            Text = detail,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Opacity = 0.7,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        var source = new TextBlock
        {
            Text = c.Source,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Opacity = 0.6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(source, 2);
        grid.Children.Add(source);
        var row = new ListViewItem { Content = grid, Tag = c, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ToolTipService.SetToolTip(row, detail);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"{c.Item.Name} {detail}");
        return row;
    }

    async Task ShowQuickJumpAsync()
    {
        var all = JumpCandidates();
        var box = new TextBox { PlaceholderText = "フォルダー名の一部を入力 (Enter で開く、Ctrl+Enter で新しいタブ)", IsSpellCheckEnabled = false };
        var results = new ListView { Height = 380, SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true };
        // 狭いウィンドウ (端に寄せたオーバーレイ) でも、はみ出さない幅にする
        var panel = new StackPanel { Spacing = 8, Width = DialogWidth(560) };
        panel.Children.Add(box);
        panel.Children.Add(results);
        var dialog = new ContentDialog
        {
            Title = "フォルダーへ移動",
            Content = panel,
            CloseButtonText = "キャンセル",
        };

        JumpCandidate? chosen = null;
        bool newTab = false;
        void Fill()
        {
            results.Items.Clear();
            foreach (var c in FilterJump(all, box.Text)) results.Items.Add(JumpRow(c));
            if (results.Items.Count > 0) results.SelectedIndex = 0;
        }
        void Accept(bool inNewTab)
        {
            if ((results.SelectedItem as ListViewItem)?.Tag is not JumpCandidate c) return;
            chosen = c;
            newTab = inNewTab;
            dialog.Hide();
        }

        box.TextChanged += (_, _) => Fill();
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        box.PreviewKeyDown += (_, e) =>
        {
            int count = results.Items.Count;
            switch (e.Key)
            {
                case VirtualKey.Down when count > 0:
                    e.Handled = true;
                    results.SelectedIndex = (results.SelectedIndex + 1) % count;
                    results.ScrollIntoView(results.SelectedItem);
                    break;
                case VirtualKey.Up when count > 0:
                    e.Handled = true;
                    results.SelectedIndex = (results.SelectedIndex - 1 + count) % count;
                    results.ScrollIntoView(results.SelectedItem);
                    break;
                case VirtualKey.Enter:
                    e.Handled = true;
                    Accept(IsDown(VirtualKey.Control));
                    break;
            }
        };
        results.ItemClick += (_, e) =>
        {
            results.SelectedItem = e.ClickedItem;
            Accept(IsDown(VirtualKey.Control));
        };
        results.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            Accept(IsDown(VirtualKey.Control));
        };
        Fill();

        await ShowDialogAsync(dialog);
        if (chosen is null) return;
        if (newTab)
        {
            NewTab(chosen.Item.Path);
        }
        else if (chosen.Tab is { } tab && _tabs.Tabs.Contains(tab))
        {
            if (tab != _tab) SwitchTo(tab);
            if (chosen.Pane is { } pane && _paneViews.TryGetValue(pane, out var pv))
            {
                ActivatePane(pv);
                pv.List.Focus(FocusState.Programmatic);
            }
        }
        else
        {
            if (await _nav.NavigateAsync(chosen.Item.Path.Length == 0 ? "PC" : chosen.Item.Path)) FileList.Focus(FocusState.Programmatic);
        }
    }
}
