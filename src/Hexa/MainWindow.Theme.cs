using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Hexa;

/// <summary>配色プリセット (「その他」→「テーマ」)。色そのものは ThemeService が全ウィンドウ分まとめて変える。</summary>
public sealed partial class MainWindow
{
    void InitializeThemeMenu()
    {
        ThemeMenu.Items.Clear();
        foreach (var preset in ThemeService.Presets)
        {
            var item = new ToggleMenuFlyoutItem { Text = preset.Name, Tag = preset.Id };
            if (!preset.IsStandard)
            {
                // 見本: 背景色の丸にアクセント色の点
                item.Icon = new FontIcon
                {
                    Glyph = "", // CircleFill
                    Foreground = new SolidColorBrush(preset.Accent),
                };
            }
            item.Click += (_, _) =>
            {
                ThemeService.Change(preset.Id);
                UpdateThemeMenu(); // 同じものを選び直したときも、チェックを戻す
            };
            ThemeMenu.Items.Add(item);
        }
        ThemeMenu.Items.Add(new MenuFlyoutSeparator());
        var edit = new MenuFlyoutItem { Text = "テーマを編集…", Icon = new FontIcon { Glyph = "" } };
        edit.Click += (_, _) => OpenSettings(SettingsPage.Theme);
        ThemeMenu.Items.Add(edit);
        UpdateThemeMenu();
    }

    void UpdateThemeMenu()
    {
        foreach (var item in ThemeMenu.Items.OfType<ToggleMenuFlyoutItem>())
        {
            item.IsChecked = Equals(item.Tag, ThemeService.Current.Id);
        }
    }

    /// <summary>背景 (Mica か単色)、明暗、ウィンドウのボタンの色を、いまのプリセットに合わせる。</summary>
    void ApplyTheme()
    {
        var p = ThemeService.Current;
        if (p.IsStandard)
        {
            if (SystemBackdrop is not MicaBackdrop) SystemBackdrop = new MicaBackdrop();
            Root.ClearValue(Panel.BackgroundProperty);
            Tabs.ClearValue(Control.BackgroundProperty);
            Root.RequestedTheme = ElementTheme.Default;
        }
        else
        {
            SystemBackdrop = null;
            Root.Background = new SolidColorBrush(p.Background);
            Tabs.Background = new SolidColorBrush(p.Strip);
            Root.RequestedTheme = p.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        }
        ThemeService.ApplyBrushes();
        ApplyCaptionButtonColors(p);
        UpdateThemeMenu();
        // フォルダーの色は配色で変わるので、アイコンを描き直す
        if (_themeApplied)
        {
            foreach (var item in Tabs.TabItems.OfType<TabViewItem>())
            {
                if (item.Tag is TabState tab) UpdateTabItem(item, tab, force: true);
            }
            RefreshSidebarLists();
            foreach (var pv in ShownPanes())
            {
                RenderList(pv, null, keepSelection: true, rebuild: true);
                UpdatePaneBar(pv);
            }
        }
        _themeApplied = true;
    }

    bool _themeApplied;

    /// <summary>最小化・最大化・閉じるのボタン。標準では Windows の色に任せる。</summary>
    void ApplyCaptionButtonColors(ThemePreset p) => ApplyCaptionButtonColors(AppWindow.TitleBar, p);

    internal static void ApplyCaptionButtonColors(Microsoft.UI.Windowing.AppWindowTitleBar bar, ThemePreset p)
    {
        if (p.IsStandard)
        {
            bar.ButtonForegroundColor = null;
            bar.ButtonInactiveForegroundColor = null;
            bar.ButtonHoverForegroundColor = null;
            bar.ButtonHoverBackgroundColor = null;
            bar.ButtonPressedForegroundColor = null;
            bar.ButtonPressedBackgroundColor = null;
            return;
        }
        bar.ButtonForegroundColor = p.Text;
        bar.ButtonInactiveForegroundColor = p.TextTertiary;
        bar.ButtonHoverForegroundColor = p.Text;
        bar.ButtonHoverBackgroundColor = ThemeService.WithAlpha(p.Text, 0x18);
        bar.ButtonPressedForegroundColor = p.Text;
        bar.ButtonPressedBackgroundColor = ThemeService.WithAlpha(p.Text, 0x30);
    }
}
