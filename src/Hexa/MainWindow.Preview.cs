using System.Globalization;
using System.Text;
using Hexa.Models;
using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace Hexa;

// スペース キーのプレビュー (Mac の Finder のクイックルックのように、ポップアップでさっと見る)。
// 開いている間は一覧にフォーカスを残すので、↑↓ で選び直すと中身も切り替わる。
public sealed partial class MainWindow
{
    const int TextPreviewBytes = 192 * 1024;
    const int MaxPdfPages = 30;
    const int MaxListItems = 1000;

    int _previewVersion;
    FileEntry? _previewEntry;

    bool IsPreviewOpen => PreviewOverlay.Visibility == Visibility.Visible;

    void TogglePreview()
    {
        if (IsPreviewOpen) ClosePreview();
        else if (FileList.SelectedItem is FileEntry entry) OpenPreview(entry);
    }

    void OpenPreview(FileEntry entry)
    {
        // パスのない項目 (スマホの中など) は中身を読めないので、プレビューしない
        if (entry.IsShellItem) return;

        PreviewOverlay.Visibility = Visibility.Visible;
        _ = LoadPreviewAsync(entry);
    }

    void ClosePreview()
    {
        if (!IsPreviewOpen) return;
        _previewVersion++;
        _previewEntry = null;
        PreviewOverlay.Visibility = Visibility.Collapsed;
        ResetPreviewContent();
        FileList.Focus(FocusState.Programmatic);
    }

    void ResetPreviewContent()
    {
        SaveTextEdit(); // 閉じる・切り替える前に、編集した内容を保存する
        _textEdit = null;
        PreviewImage.Source = null;
        PreviewImage.Visibility = Visibility.Collapsed;
        PreviewText.Text = "";
        PreviewText.Visibility = Visibility.Collapsed;
        ReleaseMedia();
        PreviewPages.Children.Clear();
        PreviewPagesScroll.Visibility = Visibility.Collapsed;
        PreviewList.ItemsSource = null;
        PreviewList.Visibility = Visibility.Collapsed;
        PreviewMessage.Visibility = Visibility.Collapsed;
        PreviewLoading.IsActive = false;
    }

    void PreviewOverlay_Tapped(object sender, TappedRoutedEventArgs e) => ClosePreview();

    void PreviewCard_Tapped(object sender, TappedRoutedEventArgs e) => e.Handled = true; // 枠の中のクリックでは閉じない

    void PreviewOverlay_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        PreviewCard.Width = Math.Max(320, e.NewSize.Width - 64);
        PreviewCard.Height = Math.Max(240, e.NewSize.Height - 48);
    }

    void PreviewOpen_Click(object sender, RoutedEventArgs e)
    {
        if (_previewEntry is FileEntry entry)
        {
            ClosePreview();
            OpenEntries([entry]);
        }
    }

    void PreviewClose_Click(object sender, RoutedEventArgs e) => ClosePreview();

    async Task LoadPreviewAsync(FileEntry entry)
    {
        int version = ++_previewVersion;
        _previewEntry = entry;
        ResetPreviewContent();
        PreviewIcon.Glyph = entry.Glyph;
        PreviewIcon.Foreground = new SolidColorBrush(entry.IconColor);
        PreviewTitle.Text = entry.Name;
        PreviewInfo.Text = InfoLine(entry);
        PreviewLoading.IsActive = true;

        try
        {
            bool shown;
            if (entry.IsDrive) shown = ShowPreviewMessage(entry.SizeText.Length > 0 ? entry.SizeText : "準備ができていません");
            else if (entry.IsDirectory) shown = await PreviewFolderAsync(entry.FullPath, version);
            else
            {
                shown = entry.Kind switch
                {
                    FileKind.Image => await PreviewImageAsync(entry.FullPath, version),
                    FileKind.Video or FileKind.Audio => await PreviewMediaAsync(entry, version),
                    FileKind.Pdf => await PreviewPdfAsync(entry.FullPath, version),
                    FileKind.Archive => await PreviewArchiveAsync(entry.FullPath, version),
                    FileKind.Text or FileKind.Code => await PreviewTextAsync(entry.FullPath, version, force: true),
                    FileKind.Other when entry.Length < 4 * 1024 * 1024 => await PreviewTextAsync(entry.FullPath, version, force: false),
                    _ => false,
                };
                if (!shown && version == _previewVersion) shown = await PreviewThumbnailAsync(entry, version);
            }
            if (!shown && version == _previewVersion) ShowPreviewMessage("この形式はプレビューできません。「開く」で関連付けられたアプリで開きます。");
        }
        catch (Exception ex)
        {
            App.Log(ex);
            if (version == _previewVersion)
            {
                ResetPreviewContent();
                ShowPreviewMessage($"プレビューできませんでした ({ex.Message})");
            }
        }
        finally
        {
            if (version == _previewVersion) PreviewLoading.IsActive = false;
        }
    }

    static string InfoLine(FileEntry entry)
    {
        var parts = new List<string> { entry.TypeText };
        if (!entry.IsDirectory && entry.Length >= 0) parts.Add(FileEntry.FormatBytes(entry.Length));
        if (entry.ModifiedText.Length > 0) parts.Add(entry.ModifiedText);
        return string.Join("   ", parts.Where(p => p.Length > 0));
    }

    bool ShowPreviewMessage(string message)
    {
        PreviewMessage.Text = message;
        PreviewMessage.VerticalAlignment = PreviewImage.Visibility == Visibility.Visible ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        PreviewMessage.Visibility = Visibility.Visible;
        return true;
    }

    void AppendInfo(string text) => PreviewInfo.Text += "   " + text;

    // ---- 画像 ----

    async Task<bool> PreviewImageAsync(string path, int version)
    {
        if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            var svg = new SvgImageSource();
            using var svgStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite).AsRandomAccessStream();
            if (await svg.SetSourceAsync(svgStream) != SvgImageSourceLoadStatus.Success || version != _previewVersion) return false;
            PreviewImage.MaxWidth = double.PositiveInfinity;
            PreviewImage.MaxHeight = double.PositiveInfinity;
            PreviewImage.Source = svg;
            PreviewImage.Visibility = Visibility.Visible;
            return true;
        }

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var stream = fs.AsRandomAccessStream();
        uint width = 0, height = 0;
        try
        {
            var decoder = await BitmapDecoder.CreateAsync(stream);
            width = decoder.OrientedPixelWidth;
            height = decoder.OrientedPixelHeight;
        }
        catch (Exception)
        {
            return false; // Windows が読めない形式 (拡張機能のない HEIC など) は縮小表示へ
        }
        stream.Seek(0);

        var bitmap = new BitmapImage();
        // 大きな写真は表示に要る大きさで読み込む (メモリの節約)
        if (width > 2560 && width >= height) bitmap.DecodePixelWidth = 2560;
        else if (height > 2560) bitmap.DecodePixelHeight = 2560;
        await bitmap.SetSourceAsync(stream);
        if (version != _previewVersion) return true;

        // 小さな画像は引き伸ばさない
        double scale = Content.XamlRoot?.RasterizationScale ?? 1;
        PreviewImage.MaxWidth = width > 0 ? width / scale : double.PositiveInfinity;
        PreviewImage.MaxHeight = height > 0 ? height / scale : double.PositiveInfinity;
        PreviewImage.Source = bitmap;
        PreviewImage.Visibility = Visibility.Visible;
        if (width > 0) AppendInfo($"{width} × {height}");
        return true;
    }

    // ---- 動画・音声 ----

    async Task<bool> PreviewMediaAsync(FileEntry entry, int version)
    {
        var file = await StorageFile.GetFileFromPathAsync(entry.FullPath);
        if (version != _previewVersion) return true;
        BitmapImage? poster = null;
        if (entry.Kind == FileKind.Audio)
        {
            // アルバムのジャケットがあれば出す
            try
            {
                using var thumb = await file.GetThumbnailAsync(ThumbnailMode.MusicView, 512);
                if (thumb is not null && thumb.Type == ThumbnailType.Image && version == _previewVersion)
                {
                    poster = new BitmapImage();
                    await poster.SetSourceAsync(thumb);
                }
            }
            catch (Exception)
            {
            }
        }
        if (version != _previewVersion) return true;
        ShowMedia(MediaSource.CreateFromStorageFile(file), poster);
        return true;
    }

    // MediaPlayerElement を使い回すと、隠して出し直すうちに映像が真っ黒になることがあるので、毎回作り直す
    MediaPlayerElement? _mediaElement;
    MediaPlayer? _mediaPlayer;
    MediaSource? _mediaSource;

    void ShowMedia(MediaSource source, BitmapImage? poster)
    {
        _mediaSource = source;
        _mediaPlayer = new MediaPlayer { AutoPlay = true, Source = source };
        _mediaElement = new MediaPlayerElement { AreTransportControlsEnabled = true, PosterSource = poster };
        _mediaElement.SetMediaPlayer(_mediaPlayer);
        PreviewMediaHost.Children.Add(_mediaElement);
    }

    /// <summary>動画・音声のプレビュー中の ← → は、10 秒戻る・進む。使ったら true。</summary>
    bool TrySeekMedia(KeyRoutedEventArgs e)
    {
        if (e.Key is not (Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right)) return false;
        if (!IsPreviewOpen || _mediaPlayer is null) return false;
        if (IsDown(Windows.System.VirtualKey.Control) || IsDown(Windows.System.VirtualKey.Menu)) return false;

        e.Handled = true;
        var session = _mediaPlayer.PlaybackSession;
        if (!session.CanSeek) return true;
        var position = session.Position + TimeSpan.FromSeconds((e.Key == Windows.System.VirtualKey.Right ? 1 : -1) * SettingsStore.Current.MediaSeekSeconds);
        if (position > session.NaturalDuration) position = session.NaturalDuration;
        session.Position = position < TimeSpan.Zero ? TimeSpan.Zero : position;
        return true;
    }

    /// <summary>テキストの編集中のキーと、再生の操作ボタンにフォーカスがあるときの ← →。</summary>
    void PreviewOverlay_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!HandleTextEditKey(e)) TrySeekMedia(e);
    }

    void ReleaseMedia()
    {
        if (_mediaElement is null) return;
        _mediaPlayer?.Pause();
        PreviewMediaHost.Children.Clear();
        _mediaElement.SetMediaPlayer(null);
        _mediaPlayer?.Dispose(); // ファイルを掴んだままにしない
        _mediaSource?.Dispose();
        _mediaElement = null;
        _mediaPlayer = null;
        _mediaSource = null;
    }

    // ---- PDF ----

    async Task<bool> PreviewPdfAsync(string path, int version)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        PdfDocument document;
        try
        {
            document = await PdfDocument.LoadFromFileAsync(file);
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x8007052B))
        {
            return ShowPreviewMessage("パスワードで保護された PDF です。");
        }
        if (version != _previewVersion) return true;
        AppendInfo($"{document.PageCount} ページ");
        PreviewPagesScroll.Visibility = Visibility.Visible;

        double scale = Content.XamlRoot?.RasterizationScale ?? 1;
        double width = Math.Max(200, PreviewCard.ActualWidth - 64);
        uint count = Math.Min(document.PageCount, MaxPdfPages);
        for (uint i = 0; i < count; i++)
        {
            using var page = document.GetPage(i);
            using var stream = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = (uint)(width * scale) });
            if (version != _previewVersion) return true;
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            if (version != _previewVersion) return true;
            PreviewPages.Children.Add(new Image { Source = bitmap, Width = width, Stretch = Stretch.Uniform });
            if (i == 0) PreviewLoading.IsActive = false;
        }
        if (document.PageCount > count)
        {
            PreviewPages.Children.Add(new TextBlock
            {
                Text = $"最初の {count} ページだけを表示しています。",
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 8),
            });
        }
        return true;
    }

    // ---- 書庫 (中身の一覧) ----

    async Task<bool> PreviewArchiveAsync(string path, int version)
    {
        try
        {
            var (items, total) = await Task.Run(() => ArchiveService.List(path, MaxListItems, CancellationToken.None));
            if (version != _previewVersion) return true;
            AppendInfo($"{total} 個の項目");
            ShowList(items
                .OrderBy(i => i.Path, StringComparer.CurrentCultureIgnoreCase)
                .Select(i => i.IsDirectory ? $"📁 {i.Path}" : $"📄 {i.Path}   ({FileEntry.FormatBytes(i.Size)})"), total);
            return true;
        }
        catch (OperationCanceledException)
        {
            return ShowPreviewMessage("パスワードで保護された書庫です。中身の一覧は展開のときに見られます。");
        }
        catch (JobException ex)
        {
            return ShowPreviewMessage(ex.Message);
        }
    }

    // ---- フォルダー ----

    async Task<bool> PreviewFolderAsync(string path, int version)
    {
        var (names, total) = await Task.Run(() =>
        {
            var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true };
            var settings = SettingsStore.Current;
            var dirs = new List<string>();
            var files = new List<string>();
            int count = 0;
            foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
            {
                if (!settings.IsVisible(info.Attributes)) continue;
                count++;
                if (dirs.Count + files.Count >= MaxListItems) continue;
                if ((info.Attributes & System.IO.FileAttributes.Directory) != 0) dirs.Add(info.Name);
                else files.Add(info.Name);
            }
            int Compare(string a, string b) => Native.Win32.StrCmpLogicalW(a, b);
            dirs.Sort(Compare);
            files.Sort(Compare);
            return (dirs.Select(d => $"📁 {d}").Concat(files.Select(f => $"📄 {f}")).ToList(), count);
        });
        if (version != _previewVersion) return true;
        AppendInfo($"{total} 個の項目");
        if (total == 0) return ShowPreviewMessage("このフォルダーは空です。");
        ShowList(names, total);
        return true;
    }

    void ShowList(IEnumerable<string> lines, int total)
    {
        var items = lines.ToList();
        if (total > items.Count) items.Add($"… ほか {total - items.Count} 個");
        PreviewList.ItemsSource = items;
        PreviewList.Visibility = Visibility.Visible;
    }

    // ---- テキスト ----

    async Task<bool> PreviewTextAsync(string path, int version, bool force)
    {
        var result = await Task.Run(() => ReadText(path));
        if (version != _previewVersion) return true;
        if (result is null) return force && ShowPreviewMessage("テキストとして表示できないファイルです。");
        ShowPreviewText(path, result);
        return true;
    }

    /// <summary>読み込んだテキスト。Editable は、全体を読めて、同じ文字コードで元のバイト列に戻せること。</summary>
    sealed record TextContent(string Text, bool Truncated, Encoding Encoding, byte[] Preamble, bool Editable);

    /// <summary>先頭を読み、テキストなら文字にして返す。バイナリなら null。文字コードは BOM → UTF-8 → Shift_JIS の順に判断する。</summary>
    static TextContent? ReadText(string path)
    {
        byte[] buffer = new byte[TextPreviewBytes];
        int length;
        bool truncated;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            length = fs.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            truncated = fs.Length > length;
        }
        var data = new ReadOnlySpan<byte>(buffer, 0, length);

        Encoding? encoding = null;
        int skip = 0;
        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) { encoding = Encoding.UTF8; skip = 3; }
        else if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) { encoding = Encoding.Unicode; skip = 2; }
        else if (data.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) { encoding = Encoding.BigEndianUnicode; skip = 2; }

        if (encoding is null)
        {
            // NUL を含むものはバイナリとみなす
            if (data[..Math.Min(data.Length, 8000)].Contains((byte)0)) return null;
            var strict = new UTF8Encoding(false, throwOnInvalidBytes: true);
            // 読み込みの終わりで文字が切れていることがあるので、最大 3 バイトまで削って試す
            for (int cut = 0; cut <= (truncated ? 3 : 0) && encoding is null; cut++)
            {
                try
                {
                    string text = strict.GetString(data[..(data.Length - cut)]);
                    return new TextContent(text, truncated, strict, [], !truncated && !text.Contains(' '));
                }
                catch (DecoderFallbackException)
                {
                }
            }
            encoding = Encoding.GetEncoding(932);
        }
        string decoded = encoding.GetString(data[skip..]);
        bool editable = !truncated && !decoded.Contains(' ') && data[skip..].SequenceEqual(encoding.GetBytes(decoded));
        return new TextContent(decoded, truncated, encoding, data[..skip].ToArray(), editable);
    }

    // ---- その他 (Windows の縮小表示) ----

    async Task<bool> PreviewThumbnailAsync(FileEntry entry, int version)
    {
        var file = await StorageFile.GetFileFromPathAsync(entry.FullPath);
        using var thumb = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 768, ThumbnailOptions.ResizeThumbnail);
        if (thumb is null || version != _previewVersion) return false;
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(thumb);
        if (version != _previewVersion) return true;
        double scale = Content.XamlRoot?.RasterizationScale ?? 1;
        PreviewImage.MaxWidth = thumb.OriginalWidth / scale;
        PreviewImage.MaxHeight = thumb.OriginalHeight / scale;
        PreviewImage.Source = bitmap;
        PreviewImage.Visibility = Visibility.Visible;
        if (thumb.Type == ThumbnailType.Icon)
        {
            ShowPreviewMessage("この形式は中身をプレビューできません。「開く」で関連付けられたアプリで開きます。");
        }
        return true;
    }
}
