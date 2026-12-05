using Hexa.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace Hexa;

/// <summary>カーソルの形を変えられる Canvas (ProtectedCursor は派生クラスからしか触れない)。</summary>
public sealed partial class ShapePreviewCanvas : Canvas
{
    InputSystemCursorShape? _shape;

    public void SetCursor(InputSystemCursorShape shape)
    {
        if (_shape == shape) return;
        _shape = shape;
        ProtectedCursor = InputSystemCursor.Create(shape);
    }
}

// 「ウィンドウの形と大きさ」の見本を、マウスで直接ドラッグして形を変える。
// 内側の縁 → 幅 (上下に寄せたときは高さ)、端に沿った両端 → 長さ、真ん中 → 端に沿った位置 (「マウスで決めた位置」になる)。
public sealed partial class SettingsWindow
{
    /// <summary>見本に描いた形 (見本の座標)。k は実際のピクセルから見本への倍率。</summary>
    sealed record ShapeGeometry(DockSide Side, double K, double ScreenW, double ScreenH, double Margin,
        double AvailW, double AvailH, double X, double Y, double W, double H)
    {
        public bool Vertical => Side is DockSide.Left or DockSide.Right;
    }

    enum ShapeDragKind { Thickness, Start, End, Move }

    sealed record ShapeDragState(ShapeDragKind Kind, Point Start, ShapeGeometry Geometry);

    ShapeGeometry? _shapeGeometry;
    ShapeDragState? _shapeDrag;
    int _previewSideIndex;

    const double ShapeGrip = 7;

    void InitializeShapeDrag(ShapePreviewCanvas canvas)
    {
        canvas.PointerMoved += (_, e) =>
        {
            var p = e.GetCurrentPoint(canvas).Position;
            if (_shapeDrag is { } drag)
            {
                DragShape(drag, p);
                e.Handled = true;
                return;
            }
            bool vertical = _shapeGeometry?.Vertical ?? true;
            canvas.SetCursor(HitShape(p) switch
            {
                ShapeDragKind.Thickness => vertical ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.SizeNorthSouth,
                ShapeDragKind.Start or ShapeDragKind.End => vertical ? InputSystemCursorShape.SizeNorthSouth : InputSystemCursorShape.SizeWestEast,
                ShapeDragKind.Move => InputSystemCursorShape.SizeAll,
                _ => InputSystemCursorShape.Arrow,
            });
        };
        canvas.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(canvas);
            if (!point.Properties.IsLeftButtonPressed || _shapeGeometry is not { } g) return;
            if (HitShape(point.Position) is not { } kind) return;
            if (!canvas.CapturePointer(e.Pointer)) return;
            _shapeDrag = new ShapeDragState(kind, point.Position, g);
            e.Handled = true;
        };
        canvas.PointerReleased += (_, e) =>
        {
            canvas.ReleasePointerCapture(e.Pointer);
            EndShapeDrag();
        };
        canvas.PointerCaptureLost += (_, _) => EndShapeDrag();
    }

    /// <summary>見本のどこを掴んだか。四角の外なら null。</summary>
    ShapeDragKind? HitShape(Point p)
    {
        if (_shapeGeometry is not { } g) return null;
        double left = g.X, top = g.Y, right = g.X + g.W, bottom = g.Y + g.H;
        if (p.X < left - ShapeGrip || p.X > right + ShapeGrip || p.Y < top - ShapeGrip || p.Y > bottom + ShapeGrip) return null;

        // 内側の縁 (画面の中央を向いた辺)
        bool inner = g.Side switch
        {
            DockSide.Right => Math.Abs(p.X - left) <= ShapeGrip,
            DockSide.Left => Math.Abs(p.X - right) <= ShapeGrip,
            DockSide.Top => Math.Abs(p.Y - bottom) <= ShapeGrip,
            _ => Math.Abs(p.Y - top) <= ShapeGrip,
        };
        if (inner) return ShapeDragKind.Thickness;

        // 端に沿った両端
        if (g.Vertical)
        {
            if (Math.Abs(p.Y - top) <= ShapeGrip) return ShapeDragKind.Start;
            if (Math.Abs(p.Y - bottom) <= ShapeGrip) return ShapeDragKind.End;
        }
        else
        {
            if (Math.Abs(p.X - left) <= ShapeGrip) return ShapeDragKind.Start;
            if (Math.Abs(p.X - right) <= ShapeGrip) return ShapeDragKind.End;
        }
        bool inside = p.X >= left && p.X <= right && p.Y >= top && p.Y <= bottom;
        return inside ? ShapeDragKind.Move : null;
    }

    void DragShape(ShapeDragState drag, Point p)
    {
        var g = drag.Geometry;
        double dx = p.X - drag.Start.X, dy = p.Y - drag.Start.Y;

        if (drag.Kind == ShapeDragKind.Thickness)
        {
            // 内側の縁を動かした分だけ、幅 (高さ) を変える
            double size = g.Side switch
            {
                DockSide.Right => g.W - dx,
                DockSide.Left => g.W + dx,
                DockSide.Top => g.H + dy,
                _ => g.H - dy,
            };
            double limit = g.Vertical ? g.AvailW : g.AvailH;
            double px = Math.Round(Math.Clamp(size, 4, limit) / g.K / 10) * 10;
            W(x =>
            {
                if (g.Vertical) x.DockWidth = Math.Clamp(px, 240, 4000);
                else x.DockHeight = Math.Clamp(px, 200, 4000);
            });
        }
        else
        {
            // 端に沿った向きで、始まりと終わり (見本の座標、余白を除いた所からの距離)
            double avail = g.Vertical ? g.AvailH : g.AvailW;
            double a0 = (g.Vertical ? g.Y : g.X) - g.Margin;
            double a1 = a0 + (g.Vertical ? g.H : g.W);
            double d = g.Vertical ? dy : dx;
            double minLen = avail * 0.2;
            switch (drag.Kind)
            {
                case ShapeDragKind.Start: a0 = Math.Clamp(a0 + d, 0, a1 - minLen); break;
                case ShapeDragKind.End: a1 = Math.Clamp(a1 + d, a0 + minLen, avail); break;
                default:
                    double shift = Math.Clamp(d, -a0, avail - a1);
                    a0 += shift; a1 += shift;
                    break;
            }
            double len = Math.Clamp(Math.Round((a1 - a0) / avail * 100), 20, 100);
            double size = avail * len / 100;
            double offset = avail - size > 0.5 ? Math.Clamp(Math.Round(a0 / (avail - size) * 100), 0, 100) : 50;
            W(x =>
            {
                x.DockLength = len;
                if (len < 100)
                {
                    x.DockAlign = DockAlign.Custom;
                    x.DockOffset = offset;
                }
            });
        }
        UpdateShapePreview();
    }

    void EndShapeDrag()
    {
        if (_shapeDrag is null) return;
        _shapeDrag = null;
        // 数値の欄を今の値に合わせる
        Commit();
        DispatcherQueue.TryEnqueue(RebuildWindowPage);
    }
}
