using System.Text.Json;

namespace Hexa.Services;

/// <summary>一覧の表示形式 (Explorer の「表示」に当たる)。Columns は Finder のカラム表示。</summary>
public enum ViewMode { Details, SmallIcons, MediumIcons, LargeIcons, ExtraLargeIcons, Columns }

/// <summary>ウィンドウを寄せる画面の端。</summary>
public enum DockSide { Right, Left, Top, Bottom }

/// <summary>端に沿った長さを 100% 未満にしたときの置き場所 (左右に寄せたときは上・中央・下)。Custom はマウスで決めた位置 (DockOffset)。</summary>
public enum DockAlign { Start, Center, End, Custom }

/// <summary>起動したとき (と 2 つ目の Hexa を起動したとき) に出すウィンドウ。</summary>
public enum StartupWindow { Overlay, Normal }

/// <summary>ウィンドウの角 (Windows 11 の DWMWA_WINDOW_CORNER_PREFERENCE と同じ値)。</summary>
public enum WindowCorner { Default = 0, Square = 1, Round = 2, RoundSmall = 3 }

/// <summary>起動したときに開くフォルダー。</summary>
public enum StartupFolder { LastTabs, Home, Computer, Custom }

/// <summary>新しいタブ (Ctrl+T・＋) で開く場所。</summary>
public enum NewTabLocation { Current, Home, Computer }

/// <summary>自分で作った配色 (色は #RRGGBB)。項目の意味は ThemePreset と同じ。</summary>
public sealed class CustomThemeSetting
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsDark { get; set; } = true;
    public string Strip { get; set; } = "#161B26";
    public string Background { get; set; } = "#1C2230";
    public string Surface { get; set; } = "#232A3A";
    public string Raised { get; set; } = "#2A3245";
    public string Text { get; set; } = "#E3E8F2";
    public string TextSecondary { get; set; } = "#A9B3C6";
    public string TextTertiary { get; set; } = "#77819A";
    public string Accent { get; set; } = "#7AA2F7";
    public string AccentText { get; set; } = "#8EB1FA";
    public string OnAccent { get; set; } = "#10141C";
    /// <summary>フォルダーのアイコンの色。空なら既定の黄色。</summary>
    public string Folder { get; set; } = "";

    public CustomThemeSetting Clone() => (CustomThemeSetting)MemberwiseClone();
}

/// <summary>サイドバーの項目のアイコン (自分で変えたもの)。空の項目は既定のまま。</summary>
public sealed class SidebarIconSetting
{
    /// <summary>Segoe Fluent Icons の記号 (1 文字)。空なら既定。</summary>
    public string Glyph { get; set; } = "";
    /// <summary>色 (#RRGGBB)。空なら既定。</summary>
    public string Color { get; set; } = "";
}

/// <summary>詳細表示の 1 列の設定 (並びはリストの順)。</summary>
public sealed class ColumnSetting
{
    public Hexa.Models.SortColumn Id { get; set; }
    /// <summary>幅 (px)。名前の列は残りの幅いっぱいなので使わない。</summary>
    public double Width { get; set; }
    /// <summary>出すか。合計サイズの列は ShowFolderSizes に従い、名前の列は必ず出す。</summary>
    public bool Visible { get; set; }

    public static List<ColumnSetting> Defaults() =>
    [
        new() { Id = Hexa.Models.SortColumn.Name, Width = 0, Visible = true },
        new() { Id = Hexa.Models.SortColumn.Modified, Width = 140, Visible = true },
        new() { Id = Hexa.Models.SortColumn.Type, Width = 170, Visible = true },
        new() { Id = Hexa.Models.SortColumn.Size, Width = 110, Visible = true },
        new() { Id = Hexa.Models.SortColumn.TotalSize, Width = 170, Visible = true },
        new() { Id = Hexa.Models.SortColumn.Created, Width = 140, Visible = false },
        new() { Id = Hexa.Models.SortColumn.Attributes, Width = 70, Visible = false },
        new() { Id = Hexa.Models.SortColumn.Accessed, Width = 140, Visible = false },
        new() { Id = Hexa.Models.SortColumn.Extension, Width = 70, Visible = false },
        new() { Id = Hexa.Models.SortColumn.Dimensions, Width = 110, Visible = false },
        new() { Id = Hexa.Models.SortColumn.DateTaken, Width = 140, Visible = false },
        new() { Id = Hexa.Models.SortColumn.Duration, Width = 80, Visible = false },
    ];

    /// <summary>設定で選べる列 (ごみ箱だけの列は入れない)。</summary>
    public static bool IsChoosable(Hexa.Models.SortColumn id) =>
        id is not (Hexa.Models.SortColumn.OriginalLocation or Hexa.Models.SortColumn.Deleted);

    /// <summary>読み込んだ設定に足りない列を足し、重複を除く。</summary>
    public static List<ColumnSetting> Normalize(List<ColumnSetting>? columns)
    {
        var result = new List<ColumnSetting>();
        foreach (var c in columns ?? [])
        {
            if (!Enum.IsDefined(c.Id) || !IsChoosable(c.Id) || result.Any(r => r.Id == c.Id)) continue;
            result.Add(c);
        }
        foreach (var d in Defaults())
        {
            if (result.All(r => r.Id != d.Id)) result.Add(d);
        }
        foreach (var c in result)
        {
            if (c.Id == Hexa.Models.SortColumn.Name) c.Visible = true;
            else if (c.Width < 40) c.Width = 40;
        }
        return result;
    }
}

/// <summary>ホットキー 1 つ分 (修飾キーの MOD_* と、仮想キー コード。マウスのボタンも仮想キー コードで持つ)。</summary>
public sealed record Hotkey(uint Modifiers, uint Key);

/// <summary>1 つのタブの区画 (分割) の保存形式。</summary>
public sealed class TabLayoutSetting
{
    /// <summary>区画のフォルダー (左から右・上から下の順)。PC は空文字。</summary>
    public List<string> Panes { get; set; } = [];
    /// <summary>並び。分割していなければ null。</summary>
    public PaneLayoutSetting? Layout { get; set; }
    /// <summary>固定したタブ。</summary>
    public bool Pinned { get; set; }
}

/// <summary>区画の並びの木の 1 つ。Children がなければ区画 (Pane は TabLayoutSetting.Panes の番号)。</summary>
public sealed class PaneLayoutSetting
{
    public int Pane { get; set; } = -1;
    public bool Vertical { get; set; }
    public List<PaneLayoutSetting>? Children { get; set; }
    public List<double>? Weights { get; set; }
}

public sealed class AppSettings
{
    /// <summary>モニター (位置と大きさ) ごとの、寄せる端。ないものは右。</summary>
    public Dictionary<string, DockSide> DockSides { get; set; } = [];
    /// <summary>表示 / 隠すのホットキー (MOD_*)。既定は Ctrl+Alt。</summary>
    public uint HotkeyModifiers { get; set; } = 0x0001 | 0x0002;
    /// <summary>ホットキーの仮想キー コード。既定は E。</summary>
    public uint HotkeyKey { get; set; } = 'E';
    /// <summary>画面の端に寄せて表示するホットキー。割り当てていない端は入れない。</summary>
    public Dictionary<DockSide, Hotkey> DockHotkeys { get; set; } = [];
    public List<string> Pinned { get; set; } = [];
    /// <summary>サイドバーの項目 (クイック アクセス・ピン留め・PC・ドライブ) ごとに変えたアイコン。キーは項目のパス。</summary>
    public Dictionary<string, SidebarIconSetting> SidebarIcons { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>最近開いたフォルダー (新しい順。クイック移動 Ctrl+P の候補)。</summary>
    public List<string> RecentFolders { get; set; } = [];
    /// <summary>旧版の「最後に開いていたフォルダー」。Tabs が空のときだけ使う。</summary>
    public string? LastPath { get; set; }
    /// <summary>開いているタブのフォルダー (左から順に。分割していれば最初の区画)。PC は空文字。</summary>
    public List<string> Tabs { get; set; } = [];
    /// <summary>開いているタブの区画と並び (Tabs と同じ順)。</summary>
    public List<TabLayoutSetting> TabLayouts { get; set; } = [];
    public bool Compact { get; set; }
    /// <summary>一覧の表示形式の既定 (FolderViewModes にないフォルダーで使う)。</summary>
    public ViewMode ViewMode { get; set; }
    /// <summary>フォルダーごとに覚えた表示形式 (キーはフォルダーのパス。PC は空文字)。</summary>
    public Dictionary<string, ViewMode> FolderViewModes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool SidebarOpen { get; set; } = true;
    /// <summary>「合計サイズ」の列 (ストレージ解析) を出す。</summary>
    public bool ShowFolderSizes { get; set; }
    public double TerminalHeight { get; set; } = 260;
    /// <summary>隠しファイルを出す (Explorer の「隠しファイル」)。</summary>
    public bool ShowHidden { get; set; }
    /// <summary>保護されたシステム ファイル (隠し属性とシステム属性の両方を持つもの) も出す。ShowHidden のときだけ効く。</summary>
    public bool ShowSystem { get; set; }
    /// <summary>詳細表示の列の並び・幅・表示 (全ウィンドウ共通)。</summary>
    public List<ColumnSetting> Columns { get; set; } = ColumnSetting.Defaults();
    /// <summary>配色プリセットの Id (全ウィンドウ共通)。既定は「標準」(Windows の設定と Mica)。</summary>
    public string Theme { get; set; } = ThemeService.StandardId;
    /// <summary>自分で作った配色 (「設定」→「テーマ」で編集)。</summary>
    public List<CustomThemeSetting> CustomThemes { get; set; } = [];

    // ---- 全般 ----
    public StartupFolder StartupFolder { get; set; } = StartupFolder.LastTabs;
    /// <summary>StartupFolder が Custom のときに開くフォルダー。</summary>
    public string StartupPath { get; set; } = "";
    /// <summary>起動したらすぐウィンドウを出す (切るとホットキーを押すまで隠れたまま)。</summary>
    public bool ShowOnStartup { get; set; } = true;
    public NewTabLocation NewTabLocation { get; set; } = NewTabLocation.Current;
    /// <summary>ほかのアプリに切り替えたら、ウィンドウを隠す。</summary>
    public bool HideOnDeactivate { get; set; }
    /// <summary>タスクトレイ (通知領域) に Hexa のアイコンを出す。</summary>
    public bool ShowTrayIcon { get; set; } = true;

    /// <summary>最後のタブを閉じようとしたら、ウィンドウを隠す (切ると何もしない)。</summary>
    public bool HideOnLastTabClose { get; set; }
    /// <summary>起動したときに出すウィンドウ (オーバーレイか、ふつうのウィンドウか)。オーバーレイは、ふだんはホットキーで出す。</summary>
    public StartupWindow LaunchWindow { get; set; } = StartupWindow.Normal;

    // ---- ふつうのウィンドウ (Ctrl+N) ----
    /// <summary>ふつうのウィンドウの不透明度 (%)。オーバーレイとは別。</summary>
    public double NormalOpacity { get; set; } = 100;
    /// <summary>最後に閉じたふつうのウィンドウの位置と大きさ (画面のピクセル)。幅が 0 なら未設定。</summary>
    public int NormalX { get; set; }
    public int NormalY { get; set; }
    public int NormalWidth { get; set; }
    public int NormalHeight { get; set; }
    public bool NormalMaximized { get; set; }

    // ---- ウィンドウの形と大きさ ----
    /// <summary>左右に寄せたときの幅 (拡大率 100% でのピクセル)。</summary>
    public double DockWidth { get; set; } = 460;
    /// <summary>上下に寄せたときの高さ (拡大率 100% でのピクセル)。</summary>
    public double DockHeight { get; set; } = 380;
    /// <summary>端に沿った長さ (作業領域に対する %)。</summary>
    public double DockLength { get; set; } = 100;
    public DockAlign DockAlign { get; set; } = DockAlign.Center;
    /// <summary>DockAlign が Custom のときの位置 (端に沿って動かせる範囲の %。0 で先頭、100 で末尾)。</summary>
    public double DockOffset { get; set; } = 50;
    /// <summary>画面の端との間の空き (拡大率 100% でのピクセル)。</summary>
    public double DockMargin { get; set; }
    public WindowCorner Corner { get; set; } = WindowCorner.Default;
    /// <summary>オーバーレイ (端に寄せたウィンドウ) の不透明度 (%)。</summary>
    public double Opacity { get; set; } = 100;
    /// <summary>オーバーレイを、ほかのウィンドウ (最大化したものも) より常に手前に出す。</summary>
    public bool OverlayOnTop { get; set; } = true;
    /// <summary>手で変えた幅・高さを覚えて、次に出すときも使う。</summary>
    public bool RememberResize { get; set; } = true;
    /// <summary>ウィンドウの大きさを手で変えられる。</summary>
    public bool Resizable { get; set; } = true;

    // ---- 表示 ----
    public bool ShowCommandBar { get; set; } = true;
    public bool ShowStatusBar { get; set; } = true;
    /// <summary>ステータスバーの右端に、ホットキーの案内を出す。</summary>
    public bool ShowHotkeyHint { get; set; } = true;
    /// <summary>サイドバーの幅 (ウィンドウが狭いときは 150 まで縮める)。</summary>
    public double SidebarWidth { get; set; } = 220;
    /// <summary>サイドバーの「PC」の下にドライブを出す。</summary>
    public bool SidebarDrivesExpanded { get; set; } = true;
    /// <summary>サイドバーを閉じたとき、アイコンだけの細い列を残す (切るとすべて隠す)。</summary>
    public bool SidebarIconsWhenClosed { get; set; } = true;
    /// <summary>分割した区画の最小の幅・高さ (拡大率 100% でのピクセル)。足りなければ区画を細く縮める。</summary>
    public double MinPaneWidth { get; set; } = 280;
    public double MinPaneHeight { get; set; } = 200;
    public bool ShowQuickAccess { get; set; } = true;
    public bool ShowPinned { get; set; } = true;
    /// <summary>フォルダーをファイルより先に並べる。</summary>
    public bool FoldersFirst { get; set; } = true;
    /// <summary>拡張子ごとにアイコンに色を付ける (切るとファイルは灰色)。</summary>
    public bool ColorIcons { get; set; } = true;
    /// <summary>中アイコン以上で、ファイルのアイコンに拡張子の札 (「PNG」など) を重ねる。</summary>
    public bool ShowExtensionBadges { get; set; } = true;
    /// <summary>中アイコン以上で、画像などの縮小表示を出す。</summary>
    public bool ShowThumbnails { get; set; } = true;
    /// <summary>隠しファイルを薄く表示する。</summary>
    public bool DimHidden { get; set; } = true;
    /// <summary>パンくずではなく、いつもパスの入力欄を出す。</summary>
    public bool ShowPathText { get; set; }
    /// <summary>ツールバーの「Explorer で開く」ボタンを出す。</summary>
    public bool ShowExplorerButton { get; set; } = true;

    // ---- アップデート ----
    /// <summary>起動したら (1 日に 1 回まで) 新しい版を調べる。</summary>
    public bool AutoCheckUpdates { get; set; } = true;
    /// <summary>最後に新しい版を調べた時刻 (UTC)。</summary>
    public DateTime LastUpdateCheck { get; set; }
    /// <summary>「この版をスキップ」した版のタグ。</summary>
    public string SkippedUpdate { get; set; } = "";

    // ---- 操作 ----
    /// <summary>ZIP・7z・RAR を開くと、その場に展開する (切ると関連付けのアプリで開く)。</summary>
    public bool ExtractOnOpen { get; set; } = true;
    /// <summary>一覧で文字を打つと、その名前の項目へ移る。</summary>
    public bool TypeToSelect { get; set; } = true;
    /// <summary>マウスの戻る・進むボタンでフォルダーを移る。</summary>
    public bool MouseBackForward { get; set; } = true;
    /// <summary>Backspace で前のフォルダーに戻る (切ると上のフォルダーへ)。</summary>
    public bool BackspaceGoesBack { get; set; } = true;
    /// <summary>動画・音声のプレビューで ← → を押したときに動かす秒数。</summary>
    public double MediaSeekSeconds { get; set; } = 10;
    /// <summary>新しいフォルダーの既定の名前。</summary>
    public string NewFolderName { get; set; } = "新しいフォルダー";

    /// <summary>手で書き換えた設定ファイルなどで、範囲の外の値を直す。</summary>
    public void Clamp()
    {
        DockWidth = Math.Clamp(DockWidth, 240, 4000);
        DockHeight = Math.Clamp(DockHeight, 200, 4000);
        DockLength = Math.Clamp(DockLength, 20, 100);
        DockMargin = Math.Clamp(DockMargin, 0, 400);
        Opacity = Math.Clamp(Opacity, 30, 100);
        NormalOpacity = Math.Clamp(NormalOpacity, 30, 100);
        DockOffset = Math.Clamp(DockOffset, 0, 100);
        MinPaneWidth = Math.Clamp(MinPaneWidth, 120, 2000);
        MinPaneHeight = Math.Clamp(MinPaneHeight, 100, 2000);
        SidebarWidth = Math.Clamp(SidebarWidth, 120, 600);
        MediaSeekSeconds = Math.Clamp(MediaSeekSeconds, 1, 600);
        if (string.IsNullOrWhiteSpace(NewFolderName)) NewFolderName = "新しいフォルダー";
        CustomThemes ??= [];
        RecentFolders ??= [];
        TabLayouts ??= [];
        FolderViewModes = new Dictionary<string, ViewMode>(FolderViewModes ?? [], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>この属性の項目を一覧に出すか。どちらも切っているときは、隠し属性かシステム属性があれば出さない。</summary>
    public bool IsVisible(FileAttributes attributes)
    {
        bool hidden = (attributes & FileAttributes.Hidden) != 0;
        bool system = (attributes & FileAttributes.System) != 0;
        if (!ShowHidden) return !hidden && !system;
        return ShowSystem || !(hidden && system);
    }
}

/// <summary>%LOCALAPPDATA%\Hexa\settings.json に設定を保存する。</summary>
public static class SettingsStore
{
    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hexa");
    static readonly string FilePath = Path.Combine(Folder, "settings.json");
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Current { get; private set; } = new();

    /// <summary>ピン留めが変わった (すべてのウィンドウの左側一覧を更新する)。</summary>
    public static event EventHandler? PinnedChanged;

    /// <summary>表示の設定 (コンパクト、サイドバー、合計サイズ) が変わった。すべてのウィンドウに反映する。</summary>
    public static event EventHandler? ViewChanged;

    public static void Load()
    {
        if (!File.Exists(FilePath)) return;
        try
        {
            Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new();
            Current.Columns = ColumnSetting.Normalize(Current.Columns);
            // JSON から読んだ辞書は大文字小文字を区別するので、区別しないものに入れ直す
            Current.SidebarIcons = new(Current.SidebarIcons ?? [], StringComparer.OrdinalIgnoreCase);
            Current.Clamp();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // 壊れた設定ファイルは上書きで消さず、退避しておく
            try { File.Copy(FilePath, FilePath + ".bak", overwrite: true); } catch { }
            Current = new();
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(Current, JsonOptions));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
        }
    }

    /// <summary>フォルダーの表示形式 (覚えていなければ既定)。</summary>
    public static ViewMode ViewModeFor(string path) =>
        Current.FolderViewModes.TryGetValue(path, out var mode) && Enum.IsDefined(mode) ? mode : Current.ViewMode;

    /// <summary>覚えておくフォルダーの数の上限 (古いものから忘れる)。</summary>
    const int MaxFolderViewModes = 3000;

    /// <summary>フォルダーの表示形式を覚えて、全ウィンドウに反映する。</summary>
    public static void SetFolderViewMode(string path, ViewMode mode)
    {
        ChangeView(s =>
        {
            s.FolderViewModes.Remove(path); // 後ろ (新しい方) へ入れ直す
            if (mode != s.ViewMode) s.FolderViewModes[path] = mode;
            while (s.FolderViewModes.Count > MaxFolderViewModes) s.FolderViewModes.Remove(s.FolderViewModes.Keys.First());
        });
    }

    const int MaxRecentFolders = 200;

    /// <summary>開いたフォルダーを「最近開いたフォルダー」の先頭に入れる (ファイルへの保存は、ほかの設定と一緒に)。</summary>
    public static void AddRecentFolder(string path)
    {
        var list = Current.RecentFolders;
        if (list.Count > 0 && string.Equals(list[0], path, StringComparison.OrdinalIgnoreCase)) return;
        list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, path);
        if (list.Count > MaxRecentFolders) list.RemoveRange(MaxRecentFolders, list.Count - MaxRecentFolders);
    }

    public static bool IsPinned(string path) =>

        Current.Pinned.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));

    public static void SetPinned(string path, bool pinned)
    {
        if (string.IsNullOrEmpty(path) || IsPinned(path) == pinned) return;
        if (pinned) Current.Pinned.Add(path);
        else Current.Pinned.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        Save();
        PinnedChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>サイドバーの項目のアイコンが変わった (すべてのウィンドウの左側一覧を作り直す)。</summary>
    public static event EventHandler? SidebarIconsChanged;

    /// <summary>サイドバーの項目のアイコンを変える。null か、記号も色も空なら既定に戻す。</summary>
    public static void SetSidebarIcon(string path, SidebarIconSetting? icon)
    {
        if (icon is null || (icon.Glyph.Length == 0 && icon.Color.Length == 0)) Current.SidebarIcons.Remove(path);
        else Current.SidebarIcons[path] = icon;
        Save();
        SidebarIconsChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>サイドバーのアイコンをすべて既定に戻す。</summary>
    public static void ResetSidebarIcons()
    {
        Current.SidebarIcons.Clear();
        Save();
        SidebarIconsChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void ChangeView(Action<AppSettings> change)
    {
        change(Current);
        Save();
        ViewChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>ウィンドウの形・大きさ・最前面などが変わった。表示中のウィンドウを置き直す。</summary>
    public static event EventHandler? WindowChanged;

    public static void ChangeWindow(Action<AppSettings> change)
    {
        change(Current);
        Current.Clamp();
        Save();
        WindowChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>既定に戻す。タブ・ピン留め・ホットキー・寄せる端・列は残す。</summary>
    public static void ResetPreferences()
    {
        var old = Current;
        Current = new AppSettings
        {
            Pinned = old.Pinned,
            RecentFolders = old.RecentFolders,
            Tabs = old.Tabs,
            TabLayouts = old.TabLayouts,
            FolderViewModes = old.FolderViewModes,
            NormalX = old.NormalX,
            NormalY = old.NormalY,
            NormalWidth = old.NormalWidth,
            NormalHeight = old.NormalHeight,
            NormalMaximized = old.NormalMaximized,
            DockSides = old.DockSides,
            HotkeyModifiers = old.HotkeyModifiers,
            HotkeyKey = old.HotkeyKey,
            DockHotkeys = old.DockHotkeys,
            Columns = old.Columns,
            CustomThemes = old.CustomThemes,
            SidebarIcons = old.SidebarIcons,
        };
        Save();
        ViewChanged?.Invoke(null, EventArgs.Empty);
        WindowChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string FilePathForDisplay => FilePath;
}
