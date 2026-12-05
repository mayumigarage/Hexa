using System.ComponentModel;
using Hexa.Models;
using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Hexa.Controls;

/// <summary>
/// 詳細表示の 1 行。列の並び・幅は区画の ColumnLayout に従い、変わったら作り直す。
/// 行は使い回されるので、項目 (DataContext) が変わったら中身の文字だけを入れ替える。
/// </summary>
public sealed partial class DetailsRow : Grid
{
    ColumnLayout? _layout;
    FileEntry? _entry;
    List<SortColumn> _built = [];
    readonly Dictionary<SortColumn, FrameworkElement> _cells = [];
    FontIcon? _icon;
    Image? _image;
    TextBlock? _name;
    TextBlock? _total;
    ProgressBar? _ratio;

    public DetailsRow()
    {
        ColumnSpacing = 12;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        DataContextChanged += (_, args) => SetEntry(args.NewValue as FileEntry);
    }

    void Attach()
    {
        if (_layout is not null) return;
        DependencyObject? parent = this;
        while (parent is not null and not ListViewBase) parent = VisualTreeHelper.GetParent(parent);
        _layout = (parent as ListViewBase)?.Tag as ColumnLayout;
        if (_layout is null) return;
        _layout.Changed += Layout_Changed;
        ApplyLayout();
        // 一覧に入る前に項目が来ていたら、ここで変更の通知を受け始める
        var entry = DataContext as FileEntry;
        _entry = null;
        SetEntry(entry);
    }

    void Detach()
    {
        if (_layout is not null) _layout.Changed -= Layout_Changed;
        _layout = null;
        SetEntry(null);
    }

    void Layout_Changed(object? sender, EventArgs e)
    {
        ApplyLayout();
        Fill();
    }

    /// <summary>
    /// ドラッグの絵は行の見た目がそのまま使われるので、ドラッグ中はアイコンと名前だけの幅に縮める (Explorer と同じ)。
    /// </summary>
    public void SetCompact(bool compact)
    {
        if (_layout is null) return;
        ColumnSpacing = compact ? 0 : 12;
        foreach (var (id, cell) in _cells) cell.Visibility = !compact || id == SortColumn.Name ? Visibility.Visible : Visibility.Collapsed;
        if (!compact)
        {
            ApplyLayout();
            return;
        }
        for (int i = 0; i < _built.Count; i++)
        {
            ColumnDefinitions[i].Width = _built[i] == SortColumn.Name ? GridLength.Auto : new GridLength(0);
        }
    }

    void ApplyLayout()
    {
        if (_layout is null) return;
        var columns = _layout.Columns;
        var ids = columns.Select(c => c.Id).ToList();
        if (!ids.SequenceEqual(_built))
        {
            Children.Clear();
            _cells.Clear();
            ColumnDefinitions.Clear();
            for (int i = 0; i < ids.Count; i++)
            {
                ColumnDefinitions.Add(new ColumnDefinition());
                var cell = CreateCell(ids[i]);
                SetColumn(cell, i);
                Children.Add(cell);
                _cells[ids[i]] = cell;
            }
            _built = ids;
        }
        for (int i = 0; i < columns.Count; i++)
        {
            ColumnDefinitions[i].Width = columns[i].IsStar ? new GridLength(1, GridUnitType.Star) : new GridLength(columns[i].Width);
        }
    }

    FrameworkElement CreateCell(SortColumn id)
    {
        switch (id)
        {
            case SortColumn.Name:
                var grid = new Grid { ColumnSpacing = 12 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                _icon = new FontIcon { FontSize = 16 };
                // ショートカットやアプリは Windows のアイコンを重ねる (読めたら記号を隠す)
                _image = new Image { Width = 16, Height = 16, Stretch = Stretch.Uniform };
                _name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                SetColumn(_name, 1);
                grid.Children.Add(_icon);
                grid.Children.Add(_image);
                grid.Children.Add(_name);
                return grid;
            case SortColumn.TotalSize:
                var total = new Grid { VerticalAlignment = VerticalAlignment.Center };
                total.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                total.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                _total = new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                };
                _ratio = new ProgressBar { Maximum = 100, MinHeight = 3 };
                SetRow(_ratio, 1);
                total.Children.Add(_total);
                total.Children.Add(_ratio);
                return total;
            default:
                return new TextBlock
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = ColumnLayout.IsRightAligned(id) ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
                    // Application.Resources から直接引くと、アプリ全体の明暗の色になる (配色プリセットの明暗に従わない)
                    Style = (Style)Application.Current.Resources["SecondaryTextStyle"],
                };
        }
    }

    void SetEntry(FileEntry? entry)
    {
        if (ReferenceEquals(entry, _entry)) return;
        if (_entry is not null) _entry.PropertyChanged -= Entry_PropertyChanged;
        _entry = entry;
        if (_entry is not null && _layout is not null) _entry.PropertyChanged += Entry_PropertyChanged;
        Fill();
    }

    void Entry_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FileEntry.TotalSizeText) or nameof(FileEntry.SizeRatio)) FillTotal();
        // 画像の大きさ・撮影日時・長さは後から読む
        else if (e.PropertyName == nameof(FileEntry.PropertiesLoaded)) Fill();
        else if (e.PropertyName == nameof(FileEntry.SmallIcon)) FillIcon();
    }

    void Fill()
    {
        var entry = _entry;
        if (entry is null || _layout is null) return;
        if (_icon is not null)
        {
            _icon.Glyph = entry.Glyph;
            _icon.Foreground = new SolidColorBrush(entry.IconColor);
        }
        FillIcon();
        if (_name is not null) _name.Text = entry.Name;
        foreach (var (id, cell) in _cells)
        {
            if (cell is not TextBlock text) continue;
            text.Text = id switch
            {
                SortColumn.Modified => entry.ModifiedText,
                SortColumn.Type => entry.TypeText,
                SortColumn.Size => entry.SizeText,
                SortColumn.Created => entry.CreatedText,
                SortColumn.Attributes => entry.AttributesText,
                SortColumn.OriginalLocation => entry.OriginalLocation,
                SortColumn.Deleted => entry.DeletedText,
                SortColumn.Accessed => entry.AccessedText,
                SortColumn.Extension => entry.ExtensionText,
                SortColumn.Dimensions => entry.DimensionsText,
                SortColumn.DateTaken => entry.DateTakenText,
                SortColumn.Duration => entry.DurationText,
                _ => "",
            };
        }
        // 狭いとき (名前の列しか字が入らない) は、名前の全体をツールチップで見せる
        ToolTipService.SetToolTip(this, _layout.Columns.Count <= 2 ? entry.Name : null);
        FillTotal();
    }

    void FillIcon()
    {
        if (_entry is null || _icon is null || _image is null) return;
        _image.Source = _entry.SmallIcon;
        _icon.Opacity = _entry.SmallGlyphOpacity;
    }

    void FillTotal()
    {
        if (_entry is null) return;
        if (_total is not null) _total.Text = _entry.TotalSizeText;
        if (_ratio is not null) _ratio.Value = _entry.SizeRatio;
    }
}
