using System.Globalization;
using System.Text.RegularExpressions;
using Hexa.Models;
using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hexa;

// 名前の一括変更 (いくつか選んで F2 か、右クリックの「名前の一括変更…」)。
// 「置換」は名前の中の文字を置き換え (正規表現も可)、「連番」は「名前 + 番号」に付け直す (並びは一覧の順)。
// 変更は IFileOperation でまとめて行い、Ctrl+Z でまとめて戻せる。
public sealed partial class MainWindow
{
    enum RenameMode { Replace, Number }

    sealed record RenamePlan(FileEntry Entry, string NewName, string? Problem);

    async Task BulkRenameAsync(List<FileEntry> targets)
    {
        targets = targets.Where(t => !t.IsDrive && !t.IsRecycled).ToList();
        if (targets.Count == 0) return;
        // 一覧の並び (今の並べ替え) の順で番号を振る
        var order = _view.Select((e, i) => (e, i)).ToDictionary(p => p.e, p => p.i);
        targets = targets.OrderBy(t => order.GetValueOrDefault(t, int.MaxValue)).ToList();

        var mode = new RadioButtons { Header = "方法", SelectedIndex = 0, MaxColumns = 2 };
        mode.Items.Add("文字を置き換える");
        mode.Items.Add("連番を付ける");

        var find = new TextBox { Header = "探す文字", IsSpellCheckEnabled = false };
        var replace = new TextBox { Header = "置き換える文字", IsSpellCheckEnabled = false };
        var useRegex = new CheckBox { Content = "正規表現を使う" };
        var matchCase = new CheckBox { Content = "大文字と小文字を区別する" };
        var includeExtension = new CheckBox { Content = "拡張子も対象にする" };
        var replacePanel = new StackPanel { Spacing = 6, Children = { find, replace, useRegex, matchCase, includeExtension } };

        string firstStem = targets[0].IsDirectory ? targets[0].Name : Path.GetFileNameWithoutExtension(targets[0].Name);
        var prefix = new TextBox { Header = "名前 (この後ろに番号が付きます)", Text = firstStem + "_", IsSpellCheckEnabled = false };
        var start = new NumberBox { Header = "最初の番号", Value = 1, Minimum = 0, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, SmallChange = 1 };
        var digits = new NumberBox { Header = "桁数", Value = Math.Max(2, (targets.Count + 1).ToString(CultureInfo.InvariantCulture).Length), Minimum = 1, Maximum = 10,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, SmallChange = 1 };
        var numberRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { start, digits } };
        var numberPanel = new StackPanel { Spacing = 6, Children = { prefix, numberRow }, Visibility = Visibility.Collapsed };

        var preview = new ListView { Height = 240, SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = false };
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["SecondaryTextStyle"] };
        var panel = new StackPanel
        {
            Spacing = 10,
            Width = DialogWidth(520),

            Children =
            {
                mode, replacePanel, numberPanel,
                new TextBlock { Text = "変更後の名前", Margin = new Thickness(0, 6, 0, 0) },
                preview, problem,
            },
        };
        var dialog = new ContentDialog
        {
            Title = $"名前の一括変更 ({targets.Count} 個)",
            Content = new ScrollViewer { Content = panel, MaxHeight = 640 },
            PrimaryButtonText = "変更",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Primary,
        };

        List<RenamePlan> plans = [];
        void Update()
        {
            var m = mode.SelectedIndex == 1 ? RenameMode.Number : RenameMode.Replace;
            replacePanel.Visibility = m == RenameMode.Replace ? Visibility.Visible : Visibility.Collapsed;
            numberPanel.Visibility = m == RenameMode.Number ? Visibility.Visible : Visibility.Collapsed;
            string? error = null;
            plans = m == RenameMode.Replace
                ? PlanReplace(targets, find.Text, replace.Text, useRegex.IsChecked == true, matchCase.IsChecked == true, includeExtension.IsChecked == true, out error)
                : PlanNumber(targets, prefix.Text, double.IsNaN(start.Value) ? 1 : (long)start.Value, double.IsNaN(digits.Value) ? 1 : (int)digits.Value);
            CheckConflicts(plans);

            preview.Items.Clear();
            foreach (var plan in plans)
            {
                bool changed = plan.NewName != plan.Entry.Name;
                var line = new TextBlock
                {
                    Text = changed ? $"{plan.Entry.Name}  →  {plan.NewName}" : $"{plan.Entry.Name}  (変更なし)",
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Opacity = changed ? 1 : 0.6,
                };
                if (plan.Problem is not null) line.Text += $"  ⚠ {plan.Problem}";
                ToolTipService.SetToolTip(line, line.Text);
                preview.Items.Add(line);
            }
            int bad = plans.Count(p => p.Problem is not null);
            int changes = plans.Count(p => p.NewName != p.Entry.Name);
            problem.Text = error ?? (bad > 0 ? $"{bad} 個の名前が使えません (⚠ の理由を見てください)。"
                : changes == 0 ? "変わる名前はありません。" : $"{changes} 個の名前が変わります。Ctrl+Z でまとめて戻せます。");
            dialog.IsPrimaryButtonEnabled = error is null && bad == 0 && changes > 0;
        }

        mode.SelectionChanged += (_, _) => Update();
        foreach (var box in new[] { find, replace, prefix }) box.TextChanged += (_, _) => Update();
        foreach (var check in new[] { useRegex, matchCase, includeExtension }) check.Click += (_, _) => Update();
        start.ValueChanged += (_, _) => Update();
        digits.ValueChanged += (_, _) => Update();
        find.Loaded += (_, _) => find.Focus(FocusState.Programmatic);
        Update();

        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        var renames = plans.Where(p => p.NewName != p.Entry.Name && p.Problem is null)
            .Select(p => (p.Entry.FullPath, p.NewName)).ToList();
        if (renames.Count == 0) return;
        string? failed = await FileOperations.RenameManyAsync(Hwnd, renames);
        ShowError(failed);
        var folders = renames.Select(r => Path.GetDirectoryName(r.FullPath)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        NotifyFoldersChanged(folders);
        await _nav.RefreshAsync();
    }

    static List<RenamePlan> PlanReplace(List<FileEntry> targets, string find, string replacement, bool regex, bool matchCase, bool extension, out string? error)
    {
        error = null;
        Regex? pattern = null;
        if (find.Length > 0 && regex)
        {
            try
            {
                pattern = new Regex(find, matchCase ? RegexOptions.None : RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
            }
            catch (ArgumentException ex)
            {
                error = $"正規表現が正しくありません ({ex.Message})";
            }
        }
        var plans = new List<RenamePlan>();
        foreach (var entry in targets)
        {
            if (find.Length == 0 || error is not null)
            {
                plans.Add(new RenamePlan(entry, entry.Name, null));
                continue;
            }
            bool whole = extension || entry.IsDirectory;
            string stem = whole ? entry.Name : Path.GetFileNameWithoutExtension(entry.Name);
            string ext = whole ? "" : Path.GetExtension(entry.Name);
            string replaced;
            try
            {
                replaced = pattern is not null
                    ? pattern.Replace(stem, replacement)
                    : stem.Replace(find, replacement, matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
            }
            catch (RegexMatchTimeoutException)
            {
                error = "正規表現の処理に時間がかかりすぎました。";
                replaced = stem;
            }
            plans.Add(new RenamePlan(entry, replaced + ext, null));
        }
        return plans;
    }

    static List<RenamePlan> PlanNumber(List<FileEntry> targets, string prefix, long start, int digits)
    {
        var plans = new List<RenamePlan>();
        for (int i = 0; i < targets.Count; i++)
        {
            var entry = targets[i];
            string ext = entry.IsDirectory ? "" : Path.GetExtension(entry.Name);
            string number = (start + i).ToString(new string('0', Math.Clamp(digits, 1, 10)), CultureInfo.InvariantCulture);
            plans.Add(new RenamePlan(entry, prefix + number + ext, null));
        }
        return plans;
    }

    /// <summary>使えない名前・重なる名前に、理由を付ける。</summary>
    static void CheckConflicts(List<RenamePlan> plans)
    {
        var renamed = plans.Select(p => p.Entry.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var counts = plans.GroupBy(p => Path.Combine(Path.GetDirectoryName(p.Entry.FullPath) ?? "", p.NewName), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < plans.Count; i++)
        {
            var plan = plans[i];
            if (plan.NewName == plan.Entry.Name) continue;
            string name = plan.NewName.Trim();
            string target = Path.Combine(Path.GetDirectoryName(plan.Entry.FullPath) ?? "", plan.NewName);
            string? problem =
                name.Length == 0 ? "名前が空です"
                : plan.NewName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "使えない文字があります"
                : plan.NewName != name || plan.NewName.EndsWith('.') ? "名前の前後に空白や「.」は使えません"
                : counts[target] > 1 ? "ほかの項目と同じ名前になります"
                // 名前の大文字・小文字だけを変えるときと、ほかの変える項目の今の名前は、重なっても構わない
                : !string.Equals(target, plan.Entry.FullPath, StringComparison.OrdinalIgnoreCase) && !renamed.Contains(target) && Path.Exists(target)
                    ? "同じ名前の項目がすでにあります"
                : null;
            if (problem is not null) plans[i] = plan with { Problem = problem };
        }
    }
}
