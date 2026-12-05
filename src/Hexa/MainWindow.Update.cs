using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hexa;

/// <summary>新しい版の案内 (ウィンドウの上の帯)。</summary>
public sealed partial class MainWindow
{
    void ShowUpdateBar(UpdateInfo info)
    {
        UpdateBar.Message = $"Hexa {info.Version.ToString(3)} に更新できます (今は {UpdateService.CurrentVersion.ToString(3)})。";
        UpdateBar.Tag = info;
        UpdateBar.IsOpen = true;
    }

    async void UpdateBarButton_Click(object sender, RoutedEventArgs e)
    {
        if (UpdateBar.Tag is not UpdateInfo info) return;
        try
        {
            await Controls.UpdateDialog.ShowAsync(Root.XamlRoot, Root.ActualTheme, info);
        }
        catch (Exception ex)
        {
            App.Log(ex); // ほかの画面 (ContentDialog) が開いている
        }
        if (UpdateService.Available is null) UpdateBar.IsOpen = false; // スキップした
    }
}
