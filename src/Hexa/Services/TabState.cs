namespace Hexa.Services;

/// <summary>分割の向き。Horizontal は左から右へ、Vertical は上から下へ並べる。</summary>
public enum SplitOrientation { Horizontal, Vertical }

/// <summary>区画をドラッグで落としたときの、目標の区画に対する位置。</summary>
public enum DropSide { Left, Right, Top, Bottom }

/// <summary>区画の並べ方の決まった形 (区画のバーの右クリック)。</summary>
public enum LayoutPreset
{
    /// <summary>横に並べる (既定)。</summary>
    Row,
    /// <summary>縦に並べる。</summary>
    Column,
    /// <summary>格子 (4 つなら 2×2)。</summary>
    Grid,
    /// <summary>左に 1 つ、右に残りを縦に (4 つなら 1:3)。</summary>
    MainLeft,
}

/// <summary>
/// 区画の並び (木)。葉が区画 (NavigationState)、枝が分割 (向きと、子の大きさの比)。
/// タブの一部なので、全ウィンドウで共有する。UI スレッドからだけ使う。
/// </summary>
public sealed class PaneNode
{
    PaneNode(NavigationState? pane) => Pane = pane;

    /// <summary>葉なら区画。枝なら null。</summary>
    public NavigationState? Pane { get; }
    public SplitOrientation Orientation { get; internal set; }
    public List<PaneNode> Children { get; } = [];
    /// <summary>子の大きさの比 (Children と同じ数)。</summary>
    public List<double> Weights { get; } = [];
    public bool IsLeaf => Pane is not null;

    public static PaneNode Leaf(NavigationState pane) => new(pane);

    public static PaneNode Split(SplitOrientation orientation, IEnumerable<PaneNode> children, IEnumerable<double>? weights = null)
    {
        var node = new PaneNode(null) { Orientation = orientation };
        node.Children.AddRange(children);
        node.Weights.AddRange(weights ?? node.Children.Select(_ => 1.0));
        return node;
    }

    /// <summary>区画を、左から右・上から下の順に。</summary>
    public IEnumerable<NavigationState> Leaves()
    {
        if (Pane is not null)
        {
            yield return Pane;
            yield break;
        }
        foreach (var child in Children)
        {
            foreach (var leaf in child.Leaves()) yield return leaf;
        }
    }
}

/// <summary>
/// 1 つのタブ。区画 (開いているフォルダー) を 1〜4 つ持つ。タブの組は全ウィンドウで共有するので、区画と並びも全ウィンドウで同じ。
/// どの区画を選んでいるか・縮めているかは、ウィンドウごとに持つ。UI スレッドからだけ使う。
/// </summary>
public sealed class TabState
{
    public const int MaxPanes = 4;

    List<NavigationState>? _panes;

    internal TabState(NavigationState first) => Root = PaneNode.Leaf(first);

    internal TabState(PaneNode root) => Root = root;

    public PaneNode Root { get; private set; }

    /// <summary>固定したタブ (閉じるボタンを出さず、Ctrl+W でも閉じない。タブの並びの先頭に置く)。</summary>
    public bool IsPinned { get; internal set; }

    /// <summary>区画 (左から右・上から下の順)。</summary>
    public IReadOnlyList<NavigationState> Panes => _panes ??= Root.Leaves().ToList();

    public NavigationState Primary => Panes[0];
    public bool IsSplit => !Root.IsLeaf;
    public bool CanAddPane => Panes.Count < MaxPanes;

    public string DisplayName => IsSplit ? string.Join(" | ", Panes.Select(p => p.DisplayName)) : Primary.DisplayName;
    public string DisplayPath => string.Join("\n", Panes.Select(p => p.DisplayPath));

    public bool Contains(NavigationState pane) => Panes.Contains(pane);

    void Changed() => _panes = null;

    /// <summary>区画を足す。target がなければ右端に、あれば target の side 側に。</summary>
    internal void Add(NavigationState pane, NavigationState? target, DropSide side)
    {
        var leaf = PaneNode.Leaf(pane);
        if (target is null || !Contains(target))
        {
            if (!Root.IsLeaf && Root.Orientation == SplitOrientation.Horizontal)
            {
                Root.Children.Add(leaf);
                Root.Weights.Add(Root.Weights.Average());
            }
            else
            {
                Root = PaneNode.Split(SplitOrientation.Horizontal, [Root, leaf]);
            }
        }
        else
        {
            InsertAt(leaf, target, side);
        }
        Changed();
    }

    /// <summary>区画を外す。最後の 1 つは外さない。</summary>
    internal bool Remove(NavigationState pane)
    {
        if (Root.IsLeaf || FindParent(Root, pane) is not { } found) return false;
        var (parent, index) = found;
        parent.Children.RemoveAt(index);
        parent.Weights.RemoveAt(index);
        Root = Normalize(Root);
        Changed();
        return true;
    }

    /// <summary>区画を target の side 側へ動かす (区画のバーのドラッグ)。</summary>
    internal bool Move(NavigationState pane, NavigationState target, DropSide side)
    {
        if (pane == target || !Contains(pane) || !Contains(target)) return false;
        if (!Remove(pane)) return false;
        InsertAt(PaneNode.Leaf(pane), target, side);
        Root = Normalize(Root);
        Changed();
        return true;
    }

    internal void ApplyPreset(LayoutPreset preset)
    {
        var leaves = Panes.Select(PaneNode.Leaf).ToList();
        if (leaves.Count < 2) return;
        var h = SplitOrientation.Horizontal;
        var v = SplitOrientation.Vertical;
        Root = preset switch
        {
            LayoutPreset.Column => PaneNode.Split(v, leaves),
            LayoutPreset.Grid when leaves.Count >= 3 => PaneNode.Split(h,
            [
                // 上の段が 0・1、下の段が 2・3 (3 つなら右の列は 1 つだけ)
                PaneNode.Split(v, [leaves[0], leaves[2]]),
                leaves.Count == 4 ? PaneNode.Split(v, [leaves[1], leaves[3]]) : leaves[1],
            ]),
            LayoutPreset.MainLeft when leaves.Count >= 3 => PaneNode.Split(h, [leaves[0], PaneNode.Split(v, leaves.Skip(1))]),
            _ => PaneNode.Split(h, leaves),
        };
        Changed();
    }

    /// <summary>区画の大きさをそろえる。</summary>
    internal void EqualizeWeights()
    {
        void Walk(PaneNode node)
        {
            for (int i = 0; i < node.Weights.Count; i++) node.Weights[i] = 1;
            foreach (var child in node.Children) Walk(child);
        }
        Walk(Root);
    }

    internal static void SetWeights(PaneNode split, IReadOnlyList<double> weights)
    {
        if (split.IsLeaf || split.Children.Count != weights.Count) return;
        split.Weights.Clear();
        split.Weights.AddRange(weights.Select(w => Math.Max(0.05, w)));
    }

    void InsertAt(PaneNode leaf, NavigationState target, DropSide side)
    {
        var orientation = side is DropSide.Left or DropSide.Right ? SplitOrientation.Horizontal : SplitOrientation.Vertical;
        bool after = side is DropSide.Right or DropSide.Bottom;
        if (FindParent(Root, target) is { } found)
        {
            var (parent, index) = found;
            if (parent.Orientation == orientation)
            {
                // 同じ向きの並びに差し込み、目標の区画の大きさを二つで分ける
                double w = parent.Weights[index] / 2;
                parent.Weights[index] = w;
                int at = after ? index + 1 : index;
                parent.Children.Insert(at, leaf);
                parent.Weights.Insert(at, w);
            }
            else
            {
                var node = parent.Children[index];
                parent.Children[index] = PaneNode.Split(orientation, after ? [node, leaf] : [leaf, node]);
            }
        }
        else
        {
            Root = PaneNode.Split(orientation, after ? [Root, leaf] : [leaf, Root]);
        }
    }

    static (PaneNode Parent, int Index)? FindParent(PaneNode node, NavigationState pane)
    {
        for (int i = 0; i < node.Children.Count; i++)
        {
            var child = node.Children[i];
            if (child.Pane == pane) return (node, i);
            if (FindParent(child, pane) is { } found) return found;
        }
        return null;
    }

    /// <summary>子が 1 つの分割をなくし、同じ向きの分割が入れ子になっていたら 1 つにまとめる。</summary>
    static PaneNode Normalize(PaneNode node)
    {
        if (node.IsLeaf) return node;
        for (int i = 0; i < node.Children.Count; i++) node.Children[i] = Normalize(node.Children[i]);
        if (node.Children.Count == 1) return node.Children[0];

        var children = new List<PaneNode>();
        var weights = new List<double>();
        for (int i = 0; i < node.Children.Count; i++)
        {
            var child = node.Children[i];
            double weight = node.Weights[i];
            if (!child.IsLeaf && child.Orientation == node.Orientation)
            {
                double total = child.Weights.Sum();
                for (int j = 0; j < child.Children.Count; j++)
                {
                    children.Add(child.Children[j]);
                    weights.Add(total > 0 ? weight * child.Weights[j] / total : weight / child.Children.Count);
                }
            }
            else
            {
                children.Add(child);
                weights.Add(weight);
            }
        }
        return PaneNode.Split(node.Orientation, children, weights);
    }

    // ---- 保存 ----

    internal TabLayoutSetting ToSetting()
    {
        var panes = Panes.ToList();
        PaneLayoutSetting Save(PaneNode node) => node.Pane is { } pane
            ? new PaneLayoutSetting { Pane = panes.IndexOf(pane) }
            : new PaneLayoutSetting
            {
                Vertical = node.Orientation == SplitOrientation.Vertical,
                Children = node.Children.Select(Save).ToList(),
                Weights = node.Weights.ToList(),
            };
        return new TabLayoutSetting
        {
            Panes = panes.Select(p => p.CurrentPath).ToList(),
            Layout = IsSplit ? Save(Root) : null,
            Pinned = IsPinned,
        };
    }

    /// <summary>保存した並びを、作った区画 (panes は TabLayoutSetting.Panes と同じ順) で組み立てる。壊れていれば横に並べる。</summary>
    internal static PaneNode BuildRoot(PaneLayoutSetting? layout, IReadOnlyList<NavigationState> panes)
    {
        var used = new HashSet<int>();
        PaneNode? Load(PaneLayoutSetting s)
        {
            if (s.Children is not { Count: > 0 } children)
            {
                return s.Pane >= 0 && s.Pane < panes.Count && used.Add(s.Pane) ? PaneNode.Leaf(panes[s.Pane]) : null;
            }
            var nodes = new List<PaneNode>();
            var weights = new List<double>();
            for (int i = 0; i < children.Count; i++)
            {
                if (Load(children[i]) is not { } child) continue;
                nodes.Add(child);
                weights.Add(s.Weights is { } w && i < w.Count && w[i] > 0 ? w[i] : 1);
            }
            if (nodes.Count == 0) return null;
            return nodes.Count == 1 ? nodes[0] : PaneNode.Split(s.Vertical ? SplitOrientation.Vertical : SplitOrientation.Horizontal, nodes, weights);
        }

        if (panes.Count == 1) return PaneNode.Leaf(panes[0]);
        var root = layout is null ? null : Load(layout);
        if (root is null || used.Count != panes.Count) return PaneNode.Split(SplitOrientation.Horizontal, panes.Select(PaneNode.Leaf));
        return Normalize(root);
    }
}
