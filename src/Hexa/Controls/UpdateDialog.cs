using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hexa.Controls;

/// <summary>新しい版の案内と、ダウンロード・置き換え。「今すぐ更新」で Hexa は終わり、新しい版で起動し直す。</summary>
public static class UpdateDialog
{
    static bool _open;

    public static async Task ShowAsync(XamlRoot root, ElementTheme theme, UpdateInfo info)
    {
        if (_open) return;
        _open = true;
        try
        {
            await ShowCoreAsync(root, theme, info);
        }
        finally
        {
            _open = false;
        }
    }

    static async Task ShowCoreAsync(XamlRoot root, ElementTheme theme, UpdateInfo info)
    {
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var progress = new ProgressBar { Maximum = 1, Visibility = Visibility.Collapsed };
        var notes = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(info.Notes) ? "(変更点の説明はありません)" : info.Notes.Trim(),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        };
        var content = new StackPanel
        {
            Spacing = 10,
            MinWidth = 420,
            Children =
            {
                new TextBlock
                {
                    Text = $"今の版 {UpdateService.CurrentVersion.ToString(3)} → 新しい版 {info.Version.ToString(3)}  ({FormatSize(info.AssetSize)})",
                    TextWrapping = TextWrapping.Wrap,
                },
                new ScrollViewer { MaxHeight = 260, Content = notes },
                new TextBlock
                {
                    Text = "「今すぐ更新」を押すと、ダウンロードのあと Hexa をいったん終了し、新しい版で起動し直します。タブと設定はそのまま残ります。",
                    TextWrapping = TextWrapping.Wrap,
                    Style = (Style)Application.Current.Resources["SecondaryCaptionTextStyle"],
                },
                progress,
                status,
            },
        };

        var dialog = new ContentDialog
        {
            Title = $"{info.Name} があります",
            Content = content,
            PrimaryButtonText = "今すぐ更新",
            SecondaryButtonText = "この版をスキップ",
            CloseButtonText = "あとで",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root,
            RequestedTheme = theme,
        };

        var cancel = new CancellationTokenSource();
        bool busy = false;
        dialog.Closing += (_, args) =>
        {
            // ダウンロード中に閉じたら、取りやめる
            if (busy) cancel.Cancel();
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (busy) return;
            busy = true;
            dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = false;
            dialog.CloseButtonText = "キャンセル";
            progress.Visibility = status.Visibility = Visibility.Visible;
            status.Text = "ダウンロードしています…";
            try
            {
                var report = new Progress<double>(v => progress.Value = v);
                string package = await UpdateService.DownloadAsync(info, report, cancel.Token);
                status.Text = "Hexa を終了して、新しい版に置き換えます…";
                progress.IsIndeterminate = true;
                UpdateService.StartInstaller(package);
                await Task.Delay(300);
                ((App)Application.Current).Shutdown();
            }
            catch (OperationCanceledException)
            {
                // 閉じた
            }
            catch (Exception ex)
            {
                App.Log(ex);
                busy = false;
                progress.Visibility = Visibility.Collapsed;
                status.Text = ex is InvalidOperationException ? ex.Message : $"更新できませんでした: {ex.Message}";
                dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = true;
                dialog.PrimaryButtonText = "やり直す";
                dialog.CloseButtonText = "閉じる";
            }
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Secondary) UpdateService.Skip(info);
    }

    static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";
}
