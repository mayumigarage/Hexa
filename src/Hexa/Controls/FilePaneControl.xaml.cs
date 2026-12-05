using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace Hexa.Controls;

/// <summary>ファイル一覧の 1 区画の部品。並べ方・中身は MainWindow が決める。</summary>
public sealed partial class FilePaneControl : UserControl
{
    string _stripTitle = "";
    bool _minimized;

    public FilePaneControl()
    {
        InitializeComponent();
        // 行が出入りするたびの動き (フェードやスライド) をなくす。読み直しのたびに一覧がちらつかないように
        List.ItemContainerTransitions = new TransitionCollection();
        ChildList.ItemContainerTransitions = new TransitionCollection();
        Strip.SizeChanged += (_, _) => UpdateStripOrientation();
    }

    public Grid BodyGrid => Body;
    public Grid BarGrid => Bar;
    public Rectangle BarAccentLine => BarAccent;
    public FontIcon BarIconElement => BarIcon;
    public TextBlock BarTitleText => BarTitle;
    public Button ToTab => ToTabButton;
    public Button Minimize => MinimizeButton;
    public Button ClosePane => CloseButton;
    public Grid HeaderGrid => Header;
    public Grid ListAreaGrid => ListArea;
    public ScrollViewer Ancestors => AncestorScroll;
    public StackPanel AncestorColumns => AncestorPanel;
    public ListView FileList => List;
    public Border Marquee => MarqueeRect;
    public TextBlock Empty => EmptyText;
    public Grid Child => ChildPanel;
    public ListView ChildItems => ChildList;
    public StackPanel ChildDetails => ChildInfo;
    public FontIcon ChildDetailsIcon => ChildInfoIcon;
    public Image ChildDetailsImage => ChildInfoImage;
    public TextBlock ChildDetailsName => ChildInfoName;
    public TextBlock ChildDetailsText => ChildInfoDetail;
    public Button StripButton => Strip;

    /// <summary>細い帯に縮める / 戻す。中の一覧はそのまま残す (選択やスクロール位置を保つ)。</summary>
    public bool IsMinimized
    {
        get => _minimized;
        set
        {
            if (_minimized == value) return;
            _minimized = value;
            Body.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            Strip.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public void SetStrip(string glyph, Windows.UI.Color color, string title)
    {
        StripIcon.Glyph = glyph;
        StripIcon.Foreground = new SolidColorBrush(color);
        _stripTitle = title;
        ToolTipService.SetToolTip(Strip, $"{title} (クリックで広げる)");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Strip, $"{title} を広げる");
        UpdateStripOrientation();
    }

    /// <summary>縦長の帯なら名前を縦書き (1 文字ずつ下へ)、横長なら横に並べる。</summary>
    void UpdateStripOrientation()
    {
        bool tall = Strip.ActualHeight >= Strip.ActualWidth;
        StripContent.Orientation = tall ? Orientation.Vertical : Orientation.Horizontal;
        Strip.VerticalContentAlignment = tall ? VerticalAlignment.Top : VerticalAlignment.Center;
        Strip.HorizontalContentAlignment = tall ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        if (tall)
        {
            var chars = new List<string>();
            var e = StringInfo.GetTextElementEnumerator(_stripTitle);
            while (e.MoveNext()) chars.Add(e.GetTextElement());
            StripTitle.Text = string.Join("\n", chars);
            StripTitle.TextAlignment = TextAlignment.Center;
            StripTitle.MaxHeight = Math.Max(0, Strip.ActualHeight - 48);
        }
        else
        {
            StripTitle.Text = _stripTitle;
            StripTitle.TextAlignment = TextAlignment.Left;
            StripTitle.ClearValue(MaxHeightProperty);
        }
    }
}
