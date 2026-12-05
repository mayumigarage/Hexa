using Hexa.Models;
using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Hexa;

/// <summary>サイドバーの項目 (クイック アクセス・ピン留め・PC・ドライブ) のアイコンの記号と色を変える。</summary>
public sealed partial class MainWindow
{
    /// <summary>選べる記号 (Segoe Fluent Icons)。</summary>
    static readonly (string Glyph, string Name)[] SidebarGlyphChoices =
    [
        ("", "フォルダー"), ("", "開いたフォルダー"), ("", "ライブラリ"), ("", "圧縮フォルダー"),
        ("", "ホーム"), ("", "デスクトップ"), ("", "ダウンロード"), ("", "アップロード"),
        ("", "ドキュメント"), ("", "写真"), ("", "カメラ"), ("", "音楽"),
        ("", "ビデオ"), ("", "コード"), ("", "コマンド"), ("", "ゲーム"),
        ("", "星"), ("", "ハート"), ("", "ピン"), ("", "旗"),
        ("", "タグ"), ("", "重要"), ("", "電球"), ("", "炎"),
        ("", "仕事"), ("", "学校"), ("", "本"), ("", "グラフ"),
        ("", "予定"), ("", "時計"), ("", "人"), ("", "連絡先"),
        ("", "メール"), ("", "チャット"), ("", "地球"), ("", "クラウド"),
        ("", "鍵"), ("", "キー"), ("", "設定"), ("", "工具"),
        ("", "パレット"), ("", "筆"), ("", "編集"), ("", "パズル"),
        ("", "買い物"), ("", "銀行"), ("", "旅行"), ("", "葉"),
        ("", "ドライブ"), ("", "USB"), ("", "ネットワーク"), ("", "スマホ"),
        ("", "ごみ箱"), ("", "PC"),
    ];

    /// <summary>選べる色。</summary>
    static readonly Color[] SidebarColorChoices =
    [
        FileKinds.DefaultFolderColor,
        FileKinds.Rgb(0xE5, 0x68, 0x3A), FileKinds.Rgb(0xD3, 0x3A, 0x3A), FileKinds.Rgb(0xD2, 0x52, 0xA7),
        FileKinds.Rgb(0x8B, 0x6C, 0xD9), FileKinds.Rgb(0x6E, 0x7B, 0xE0), FileKinds.Rgb(0x3D, 0x8F, 0xE0),
        FileKinds.Rgb(0x19, 0xA7, 0xB8), FileKinds.Rgb(0x2F, 0xA3, 0x6B), FileKinds.Rgb(0x7C, 0xB3, 0x42),
        FileKinds.Rgb(0xC9, 0x8B, 0x2E), FileKinds.Rgb(0x9C, 0x6B, 0x4A), FileKinds.Rgb(0x8A, 0x8F, 0x98),
        FileKinds.Rgb(0x5A, 0x67, 0x7D),
    ];

    void SettingsStore_SidebarIconsChanged(object? sender, EventArgs e) => RefreshSidebarLists();

    /// <summary>サイドバーの「クイック アクセス」の右クリック。</summary>
    void QuickList_ContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs e)
    {
        e.Handled = true;
        var container = FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
        if (container is null || QuickList.ItemFromContainer(container) is not SidebarItem item) return;
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem("開く", "", () => _ = _nav.NavigateAsync(item.Path)));
        menu.Items.Add(MenuItem("新しいタブで開く", "", () => NewTab(item.Path)));
        menu.Items.Add(MenuItem("分割して開く", "", () => AddPane(item.Path)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("アイコンを変更…", "", () => _ = EditSidebarIconAsync(item)));
        var options = new FlyoutShowOptions();
        if (e.TryGetPosition(container, out var point)) options.Position = point;
        menu.ShowAt(container, options);
    }

    /// <summary>ピン留めの項目の右クリックの「アイコンを変更…」。</summary>
    void SidebarIconMenu_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SidebarItem item) _ = EditSidebarIconAsync(item);
    }

    /// <summary>項目のアイコンの記号と色を選ぶ画面。保存するとすべてのウィンドウに反映する。</summary>
    async Task EditSidebarIconAsync(SidebarItem item)
    {
        string glyph = item.Glyph;
        Color color = item.Color;

        var previewIcon = new FontIcon { Glyph = glyph, FontSize = 32, Foreground = new SolidColorBrush(color) };
        var preview = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            Children =
            {
                previewIcon,
                new TextBlock { Text = item.Name, VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] },
            },
        };

        void UpdatePreview()
        {
            previewIcon.Glyph = glyph;
            previewIcon.Foreground = new SolidColorBrush(color);
        }

        // ---- 記号 ----
        var glyphs = new GridView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 236, Padding = new Thickness(0) };
        var choices = SidebarGlyphChoices.ToList();
        if (!choices.Any(c => c.Glyph == item.DefaultGlyph) && item.DefaultGlyph.Length > 0) choices.Insert(0, (item.DefaultGlyph, "既定"));
        if (!choices.Any(c => c.Glyph == glyph)) choices.Insert(0, (glyph, "今の記号"));
        foreach (var (g, name) in choices)
        {
            var cell = new Grid
            {
                Width = 40,
                Height = 40,
                Tag = g,
                Children = { new FontIcon { Glyph = g, FontSize = 20 } },
            };
            ToolTipService.SetToolTip(cell, name);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, name);
            glyphs.Items.Add(cell);
        }
        glyphs.SelectedIndex = choices.FindIndex(c => c.Glyph == glyph);
        glyphs.SelectionChanged += (_, _) =>
        {
            if (glyphs.SelectedItem is Grid { Tag: string g })
            {
                glyph = g;
                UpdatePreview();
            }
        };

        // ---- 色 ----
        var colors = new GridView { SelectionMode = ListViewSelectionMode.Single, Padding = new Thickness(0) };
        var colorChoices = SidebarColorChoices.ToList();
        if (!colorChoices.Contains(item.DefaultColor)) colorChoices.Insert(0, item.DefaultColor);
        void AddSwatch(Color c)
        {
            var swatch = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = new SolidColorBrush(c),
                Tag = c,
            };
            string hex = ThemeService.ToHex(c);
            ToolTipService.SetToolTip(swatch, c == item.DefaultColor ? $"既定 ({hex})" : hex);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(swatch, hex);
            colors.Items.Add(swatch);
        }
        foreach (var c in colorChoices) AddSwatch(c);
        if (!colorChoices.Contains(color))
        {
            AddSwatch(color);
            colorChoices.Add(color);
        }
        colors.SelectedIndex = colorChoices.IndexOf(color);
        colors.SelectionChanged += (_, _) =>
        {
            if (colors.SelectedItem is Border { Tag: Color c })
            {
                color = c;
                UpdatePreview();
            }
        };

        var picker = new ColorPicker
        {
            Color = color,
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false,
            IsColorChannelTextInputVisible = false,
            IsHexInputVisible = true,
        };
        picker.ColorChanged += (_, args) =>
        {
            color = args.NewColor;
            colors.SelectedIndex = colorChoices.IndexOf(color);
            UpdatePreview();
        };
        var more = new Button { Content = "その他の色…", Flyout = new Flyout { Content = picker } };

        var content = new StackPanel
        {
            Spacing = 10,
            MinWidth = 420,
            Children =
            {
                preview,
                new TextBlock { Text = "記号", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 6, 0, 0) },
                glyphs,
                new TextBlock { Text = "色", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                colors,
                more,
            },
        };

        var dialog = new ContentDialog
        {
            Title = "アイコンを変更",
            Content = new ScrollViewer { Content = content },
            PrimaryButtonText = "保存",
            SecondaryButtonText = "既定に戻す",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Primary,
            IsSecondaryButtonEnabled = item.IsCustomized,
        };

        switch (await ShowDialogAsync(dialog))
        {
            case ContentDialogResult.Primary:
                var setting = new SidebarIconSetting
                {
                    Glyph = glyph == item.DefaultGlyph ? "" : glyph,
                    Color = color == item.DefaultColor ? "" : ThemeService.ToHex(color),
                };
                SettingsStore.SetSidebarIcon(item.Path, setting);
                break;
            case ContentDialogResult.Secondary:
                SettingsStore.SetSidebarIcon(item.Path, null);
                break;
        }
    }
}
