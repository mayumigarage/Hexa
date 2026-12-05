using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Hexa.Services;

/// <summary>
/// 配色プリセット 1 つ分。Strip はタブの段、Background はツールバー・サイドバー・選んでいるタブ、
/// Surface はファイル一覧とターミナル、Raised はメニュー・ダイアログ・プレビュー・ツールチップ。
/// Text はウィンドウのボタンとターミナルの文字だけに使う (本文の文字色は Windows の白 / 黒のまま。ThemeService を参照)。
/// </summary>
public sealed record ThemePreset(
    string Id, string Name, bool IsDark,
    Color Strip, Color Background, Color Surface, Color Raised,
    Color Text, Color TextSecondary, Color TextTertiary,
    Color Accent, Color AccentText, Color OnAccent, Color? Folder = null)
{
    /// <summary>「標準」(Windows の明暗とアクセント色、背景は Mica) は色を持たない。</summary>
    public bool IsStandard => Id == ThemeService.StandardId;
    /// <summary>自分で作った配色 (設定画面で編集・削除できる)。</summary>
    public bool IsCustom => Id.StartsWith(ThemeService.CustomPrefix, StringComparison.Ordinal);
}

/// <summary>
/// 配色プリセット (全ウィンドウ共通)。WinUI の標準ブラシ (TextFillColorPrimaryBrush など) の色を、その場で書き換える。
/// メニューやタブなどの部品は、標準ブラシを StaticResource で別名にして使っているので、
/// 上書き用の辞書を足すのではなく、ブラシそのものの色を変えないと届かない。標準に戻すときは元の色に戻す。
/// </summary>
public static class ThemeService
{
    public const string StandardId = "standard";
    public const string CustomPrefix = "custom-";

    static Color C(uint rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    static readonly ThemePreset Standard = new(StandardId, "標準 (Windows の設定)", false,
        default, default, default, default, default, default, default, default, default, default);

    /// <summary>組み込みの配色と、自分で作った配色。</summary>
    public static IReadOnlyList<ThemePreset> Presets =>
        [.. BuiltIn, .. SettingsStore.Current.CustomThemes.Select(FromCustom)];

    public static ThemePreset[] BuiltIn { get; } =
    [
        Standard,
        new("midnight", "ミッドナイト", true,
            C(0x161B26), C(0x1C2230), C(0x232A3A), C(0x2A3245),
            C(0xE3E8F2), C(0xA9B3C6), C(0x77819A),
            C(0x7AA2F7), C(0x8EB1FA), C(0x10141C)),
        new("graphite", "グラファイト", true,
            C(0x141414), C(0x1B1B1B), C(0x232323), C(0x2B2B2B),
            C(0xEDEDED), C(0xB0B0B0), C(0x7A7A7A),
            C(0xF0883E), C(0xF5A15E), C(0x1B1B1B)),
        new("forest", "フォレスト", true,
            C(0x121915), C(0x18211C), C(0x1F2A24), C(0x26332C),
            C(0xE2EDE6), C(0xA7BBAE), C(0x74887B),
            C(0x5FCB9A), C(0x74D6A8), C(0x0E1612)),
        new("sakura", "サクラ", false,
            C(0xF1E1E6), C(0xF8EEF1), C(0xFFFAFB), C(0xFFFFFF),
            C(0x3A2A30), C(0x6E5A61), C(0x9A8890),
            C(0xC93F72), C(0xB13464), C(0xFFFFFF)),
        new("sepia", "セピア", false,
            C(0xE8DECB), C(0xF1E9D9), C(0xFBF6EC), C(0xFFFDF8),
            C(0x3B3226), C(0x6B5F4E), C(0x998C78),
            C(0x9C6B30), C(0x86591F), C(0xFFFFFF)),
    ];

    /// <summary>いまのプリセット。</summary>
    public static ThemePreset Current { get; private set; } = Standard;

    /// <summary>プリセットが変わった (すべてのウィンドウに反映する)。</summary>
    public static event Action? Changed;

    /// <summary>書き換えたブラシと、その元の値 (標準に戻すときに使う)。</summary>
    static readonly Dictionary<Brush, Action> Originals = [];

    /// <summary>ブラシの色を当て済みのプリセット (まだなら null)。</summary>
    static ThemePreset? _applied;

    public static ThemePreset Find(string? id) =>
        Presets.FirstOrDefault(p => p.Id == id) ?? Standard;

    /// <summary>"#RRGGBB" (か "#AARRGGBB") を色に。読めなければ fallback。</summary>
    public static Color ParseColor(string? text, Color fallback)
    {
        string hex = (text ?? "").Trim().TrimStart('#');
        if (hex.Length == 6) hex = "FF" + hex;
        if (hex.Length != 8 || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out uint v)) return fallback;
        return Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static ThemePreset FromCustom(CustomThemeSetting t)
    {
        var d = BuiltIn[1];
        return new ThemePreset(t.Id, t.Name, t.IsDark,
            ParseColor(t.Strip, d.Strip), ParseColor(t.Background, d.Background),
            ParseColor(t.Surface, d.Surface), ParseColor(t.Raised, d.Raised),
            ParseColor(t.Text, d.Text), ParseColor(t.TextSecondary, d.TextSecondary), ParseColor(t.TextTertiary, d.TextTertiary),
            ParseColor(t.Accent, d.Accent), ParseColor(t.AccentText, d.AccentText), ParseColor(t.OnAccent, d.OnAccent),
            string.IsNullOrWhiteSpace(t.Folder) ? null : ParseColor(t.Folder, Hexa.Models.FileKinds.DefaultFolderColor));
    }

    /// <summary>配色から、編集用の設定を作る。「標準」は、いまの Windows の明暗に近い色で作る。</summary>
    public static CustomThemeSetting ToCustom(ThemePreset p, string id, string name, bool windowsIsDark)
    {
        if (p.IsStandard) p = windowsIsDark ? BuiltIn[2] : BuiltIn[5];
        return new CustomThemeSetting
        {
            Id = id, Name = name, IsDark = p.IsDark,
            Strip = ToHex(p.Strip), Background = ToHex(p.Background), Surface = ToHex(p.Surface), Raised = ToHex(p.Raised),
            Text = ToHex(p.Text), TextSecondary = ToHex(p.TextSecondary), TextTertiary = ToHex(p.TextTertiary),
            Accent = ToHex(p.Accent), AccentText = ToHex(p.AccentText), OnAccent = ToHex(p.OnAccent),
            Folder = p.Folder is { } f ? ToHex(f) : "",
        };
    }

    public static string NewCustomId() => CustomPrefix + Guid.NewGuid().ToString("N")[..8];

    /// <summary>自分で作った配色を保存する (なければ足す)。いま使っている配色なら、すぐ全ウィンドウに反映する。</summary>
    public static void SaveCustom(CustomThemeSetting theme)
    {
        var list = SettingsStore.Current.CustomThemes;
        int index = list.FindIndex(t => t.Id == theme.Id);
        if (index >= 0) list[index] = theme.Clone();
        else list.Add(theme.Clone());
        SettingsStore.Save();
        if (Current.Id == theme.Id)
        {
            Current = FromCustom(theme);
            Changed?.Invoke();
            ApplyBrushes();
        }
        else
        {
            ListChanged?.Invoke();
        }
    }

    public static void DeleteCustom(string id)
    {
        SettingsStore.Current.CustomThemes.RemoveAll(t => t.Id == id);
        SettingsStore.Save();
        if (Current.Id == id) Change(StandardId);
        else ListChanged?.Invoke();
    }

    /// <summary>配色の一覧 (自分で作った配色の追加・名前・削除) が変わった。</summary>
    public static event Action? ListChanged;

    /// <summary>起動時に、保存してあるプリセットを選ぶ。色はウィンドウが明暗を決めたあとで ApplyBrushes が当てる。</summary>
    public static void Initialize() => Current = Find(SettingsStore.Current.Theme);

    /// <summary>プリセットを変えて保存し、全ウィンドウに反映する。</summary>
    public static void Change(string id)
    {
        var preset = Find(id);
        if (preset == Current) return;
        SettingsStore.Current.Theme = preset.Id;
        SettingsStore.Save();
        Current = preset;
        Changed?.Invoke();
        ListChanged?.Invoke();
        ApplyBrushes(); // ウィンドウが 1 つもないとき用 (あれば各ウィンドウの中で当て済み)
    }

    /// <summary>
    /// 標準ブラシの色を、いまのプリセットに合わせる。ウィンドウの明暗 (RequestedTheme) を決めてから呼ぶ。
    /// 一度も使っていない明暗の辞書のブラシを先に書き換えると、その明暗に切り替えたときに本文の文字色が
    /// 正しく引けなくなる (暗いモードの Windows で、明るいプリセットの文字が白のままになる)。
    /// </summary>
    public static void ApplyBrushes()
    {
        if (_applied == Current) return;
        _applied = Current;
        // 先に全部元へ戻す (明るいプリセットから暗いプリセットへ移るときは、書き換える辞書が変わる)
        foreach (var restore in Originals.Values)
        {
            try { restore(); }
            catch (Exception ex) { App.Log(ex); }
        }
        Originals.Clear();
        var preset = Current;
        if (preset.IsStandard) return;

        var dict = FindThemeDictionary(preset.IsDark);
        if (dict is null) return;

        var p = preset;
        SetSolid(dict, p.Background, "ApplicationPageBackgroundThemeBrush", "SolidBackgroundFillColorTertiaryBrush");
        SetSolid(dict, p.Strip, "SolidBackgroundFillColorBaseAltBrush");
        SetSolid(dict, p.Surface, "LayerFillColorDefaultBrush", "LayerFillColorAltBrush", "SolidBackgroundFillColorSecondaryBrush");
        SetSolid(dict, p.Raised, "SolidBackgroundFillColorBaseBrush", "SolidBackgroundFillColorQuarternaryBrush",
            "SystemControlBackgroundChromeMediumLowBrush",
            // メニューは透明なブラシの下にシステムのアクリルを敷いている。配色に合わせて塗りつぶす
            "DesktopAcrylicTransparentBrush");
        SetAcrylic(dict, p.Raised, "AcrylicInAppFillColorDefaultBrush", "AcrylicBackgroundFillColorDefaultBrush",
            "AcrylicInAppFillColorBaseBrush", "AcrylicBackgroundFillColorBaseBrush");

        // 本文の色 (TextFillColorPrimaryBrush) は、文字の既定のブラシとしてフレームワークが握っていて、
        // 起動後は色を変えられない (E_ACCESSDENIED)。Windows の白 / 黒に近い色のままにする。
        SetSolid(dict, p.TextSecondary, "TextFillColorSecondaryBrush");
        SetSolid(dict, p.TextTertiary, "TextFillColorTertiaryBrush");

        SetSolid(dict, p.Accent, "AccentFillColorDefaultBrush", "SystemControlHighlightAccentBrush");
        // 入力欄のフォーカスの下線 (グラデーションの最初の色がアクセント色)
        SetFirstGradientStop(dict, p.Accent, "TextControlElevationBorderFocusedBrush");
        SetSolid(dict, WithAlpha(p.Accent, 0xE6), "AccentFillColorSecondaryBrush");
        SetSolid(dict, WithAlpha(p.Accent, 0xCC), "AccentFillColorTertiaryBrush");
        SetSolid(dict, p.AccentText, "AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush",
            "AccentTextFillColorTertiaryBrush");
        SetSolid(dict, p.OnAccent, "TextOnAccentFillColorPrimaryBrush", "TextOnAccentFillColorSecondaryBrush");
    }

    public static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    static void SetSolid(ResourceDictionary dict, Color color, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (!dict.TryGetValue(key, out var value) || value is not SolidColorBrush brush) continue;
            if (!Originals.ContainsKey(brush))
            {
                var original = brush.Color;
                Originals[brush] = () => brush.Color = original;
            }
            TrySet(key, () => brush.Color = color);
        }
    }

    static void SetFirstGradientStop(ResourceDictionary dict, Color color, string key)
    {
        if (!dict.TryGetValue(key, out var value) || value is not LinearGradientBrush { GradientStops.Count: > 0 } brush) return;
        var stop = brush.GradientStops[0];
        if (!Originals.ContainsKey(brush))
        {
            var original = stop.Color;
            Originals[brush] = () => stop.Color = original;
        }
        TrySet(key, () => stop.Color = color);
    }

    /// <summary>フレームワークが握っていて変えられないブラシもある (E_ACCESSDENIED)。そのブラシだけ諦めて続ける。</summary>
    static void TrySet(string key, Action set)
    {
        try { set(); }
        catch (Exception ex) { App.Log(new InvalidOperationException($"テーマの色を変えられません: {key}", ex)); }
    }

    static void SetAcrylic(ResourceDictionary dict, Color color, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (!dict.TryGetValue(key, out var value) || value is not AcrylicBrush brush) continue;
            if (!Originals.ContainsKey(brush))
            {
                var (tint, fallback, opacity, luminosity) =
                    (brush.TintColor, brush.FallbackColor, brush.TintOpacity, brush.TintLuminosityOpacity);
                Originals[brush] = () =>
                {
                    brush.TintColor = tint;
                    brush.FallbackColor = fallback;
                    brush.TintOpacity = opacity;
                    brush.TintLuminosityOpacity = luminosity;
                };
            }
            TrySet(key, () =>
            {
                brush.TintColor = color;
                brush.FallbackColor = color;
                brush.TintOpacity = 0.9;
                brush.TintLuminosityOpacity = 0.95;
            });
        }
    }

    /// <summary>XamlControlsResources の明るい / 暗いテーマの辞書 (暗いほうは "Default" の名前で入っている)。</summary>
    static ResourceDictionary? FindThemeDictionary(bool dark)
    {
        string[] keys = dark ? ["Dark", "Default"] : ["Light"];
        return Search(Application.Current.Resources);

        ResourceDictionary? Search(ResourceDictionary dict)
        {
            foreach (var key in keys)
            {
                if (dict.ThemeDictionaries.TryGetValue(key, out var found) && found is ResourceDictionary rd
                    && rd.ContainsKey("TextFillColorPrimaryBrush"))
                {
                    return rd;
                }
            }
            foreach (var merged in dict.MergedDictionaries)
            {
                if (Search(merged) is { } result) return result;
            }
            return null;
        }
    }
}
