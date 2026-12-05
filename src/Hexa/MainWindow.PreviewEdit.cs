using System.Text;
using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Hexa;

// プレビューのテキストの編集。プレビューを閉じる・切り替えるときに自動で保存する (Ctrl+S でも保存)。
// 元のバイト列を再現できないもの (途中までの読み込み、文字コードが合わないものなど) は読み取り専用にする。
public sealed partial class MainWindow
{
    /// <summary>編集中のファイル。Original は保存済みの内容 (TextBox の改行は \r)。</summary>
    sealed class TextEdit
    {
        public required string Path;
        public required string Original;
        public required Encoding Encoding;
        public required byte[] Preamble;
        public required string NewLine;
        public DateTime WriteTime;
        public long Length;
    }

    TextEdit? _textEdit;

    /// <summary>読み込んだテキストを出す。編集できるなら、保存に必要なことを覚えておく。</summary>
    void ShowPreviewText(string path, TextContent content)
    {
        var info = new FileInfo(path);
        bool editable = content.Editable && !info.IsReadOnly && _previewEntry is { IsRecycled: false };
        PreviewText.IsReadOnly = !editable;
        PreviewText.Text = content.Text;
        PreviewText.ClearUndoRedoHistory(); // Ctrl+Z で前のファイルの内容に戻らないように
        PreviewText.Visibility = Visibility.Visible;
        if (content.Truncated) AppendInfo("(最初の部分だけを表示・編集不可)");
        else if (!editable) AppendInfo("(読み取り専用)");
        if (!editable) return;

        _textEdit = new TextEdit
        {
            Path = path,
            Original = PreviewText.Text,
            Encoding = content.Encoding,
            Preamble = content.Preamble,
            NewLine = content.Text.Contains("\r\n") ? "\r\n"
                : content.Text.Contains('\n') ? "\n"
                : content.Text.Contains('\r') ? "\r" : "\r\n",
            WriteTime = info.LastWriteTimeUtc,
            Length = info.Length,
        };
    }

    /// <summary>編集中か (一覧の読み直しで、プレビューを作り直してはいけない状態)。</summary>
    bool IsEditingText(string path) =>
        _textEdit is { } edit && NavigationState.SamePath(edit.Path, path) &&
        (PreviewText.FocusState != FocusState.Unfocused || PreviewText.Text != edit.Original);

    /// <summary>変更があれば保存する。保存したら true。</summary>
    bool SaveTextEdit()
    {
        if (_textEdit is not { } edit) return false;
        string text = PreviewText.Text;
        if (text == edit.Original) return false;

        try
        {
            string content = text.ReplaceLineEndings("\r").Replace("\r", edit.NewLine);
            var encoding = edit.Encoding;
            byte[] preamble = edit.Preamble;
            var notes = new List<string>();

            // 元の文字コードで書けない文字が入ったら、文字を失わないように UTF-8 にする
            if (encoding.GetString(encoding.GetBytes(content)) != content)
            {
                encoding = new UTF8Encoding(false);
                preamble = [0xEF, 0xBB, 0xBF];
                notes.Add("元の文字コードで表せない文字があるため、UTF-8 で保存しました。");
            }

            // ほかで書き換えられていたら、上書きせず別名で保存する
            string path = edit.Path;
            var info = new FileInfo(path);
            if (info.Exists && (info.LastWriteTimeUtc != edit.WriteTime || info.Length != edit.Length))
            {
                path = PathUtil.UniquePath(path);
                notes.Add($"ほかで変更されていたため、{Path.GetFileName(path)} として保存しました。");
            }

            // 作り直さずに中身だけを入れ替える (隠し属性やアクセス権を保つ)
            using (var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
            {
                fs.SetLength(0);
                fs.Write(preamble);
                fs.Write(encoding.GetBytes(content));
            }

            var saved = new FileInfo(path);
            edit.Path = path;
            edit.Original = text;
            edit.Encoding = encoding;
            edit.Preamble = preamble;
            edit.WriteTime = saved.LastWriteTimeUtc;
            edit.Length = saved.Length;
            if (notes.Count > 0) ShowError(string.Join(" ", notes));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 閉じるときに失敗しても内容を失わないように、クリップボードに残す
            var data = new DataPackage();
            data.SetText(text.ReplaceLineEndings(edit.NewLine));
            Clipboard.SetContent(data);
            ShowError($"{Path.GetFileName(edit.Path)} を保存できませんでした。編集した内容はクリップボードにコピーしました ({ex.Message})");
            return false;
        }
    }

    /// <summary>編集中の Ctrl+S (保存)、Esc (保存して閉じる)、Tab (タブ文字の入力)。</summary>
    bool HandleTextEditKey(KeyRoutedEventArgs e)
    {
        if (PreviewText.FocusState == FocusState.Unfocused) return false;
        bool ctrl = IsDown(VirtualKey.Control);

        if (e.Key == VirtualKey.Escape) ClosePreview();
        else if (e.Key == VirtualKey.S && ctrl)
        {
            if (SaveTextEdit()) AppendInfo("保存しました");
        }
        else if (e.Key == VirtualKey.Tab && !ctrl && !IsDown(VirtualKey.Shift) && !PreviewText.IsReadOnly)
        {
            int start = PreviewText.SelectionStart;
            PreviewText.SelectedText = "\t";
            PreviewText.Select(start + 1, 0);
        }
        else return false;

        e.Handled = true;
        return true;
    }
}
