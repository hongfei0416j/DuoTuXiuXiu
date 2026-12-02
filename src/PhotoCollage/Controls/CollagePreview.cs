using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using DuoTuXiuXiu.Models;
using DuoTuXiuXiu.Services;

namespace DuoTuXiuXiu.Controls;

/// <summary>预览中直接拖动图片改变位置后的通知参数。</summary>
public sealed class ImageOffsetChangedEventArgs : EventArgs
{
    public ImageOffsetChangedEventArgs(int index, double offsetX, double offsetY)
    {
        Index = index;
        OffsetX = offsetX;
        OffsetY = offsetY;
    }

    /// <summary>图片在列表中的序号（与格子序号一致）。</summary>
    public int Index { get; }

    /// <summary>相对格子宽度的水平偏移，范围 ±MaxOffset。</summary>
    public double OffsetX { get; }

    /// <summary>相对格子高度的垂直偏移，范围 ±MaxOffset。</summary>
    public double OffsetY { get; }
}

/// <summary>请求交换两张图片位置的参数（预览中把一张图拖到另一张上松手）。</summary>
public sealed class ImageSwapEventArgs : EventArgs
{
    public ImageSwapEventArgs(int fromIndex, int toIndex)
    {
        FromIndex = fromIndex;
        ToIndex = toIndex;
    }

    /// <summary>被拖动的图片序号。</summary>
    public int FromIndex { get; }

    /// <summary>拖放目标格子的图片序号，松手后两张图互换位置。</summary>
    public int ToIndex { get; }
}

/// <summary>拖动格子分隔线调整相邻两格大小后触发，携带全部格子的归一化矩形。</summary>
public sealed class CellLayoutChangedEventArgs : EventArgs
{
    public CellLayoutChangedEventArgs(IReadOnlyList<Rect> rects) => Rects = rects;
    public IReadOnlyList<Rect> Rects { get; }
}

/// <summary>
/// 拼图实时预览控件（自绘，非布局拼贴）。支持缩放 / 旋转 / 水平翻转，
/// 并支持在预览上直接点选、拖动单张图片做上下左右微调（到图片边缘自动停，不留白），
/// 也可以把一张图拖到另一张上松手交换位置。
/// </summary>
public class CollagePreview : Control
{
    /// <summary>单张图片允许的最大偏移（以格子宽 / 高为单位）。</summary>
    public const double MaxOffset = CollageImage.MaxOffset;

    public static readonly StyledProperty<CollageScene?> SceneProperty =
        AvaloniaProperty.Register<CollagePreview, CollageScene?>(nameof(Scene));

    public static readonly StyledProperty<double> ViewZoomProperty =
        AvaloniaProperty.Register<CollagePreview, double>(nameof(ViewZoom), 1);

    public static readonly StyledProperty<double> ViewRotationProperty =
        AvaloniaProperty.Register<CollagePreview, double>(nameof(ViewRotation));

    public static readonly StyledProperty<bool> FlipHorizontalProperty =
        AvaloniaProperty.Register<CollagePreview, bool>(nameof(FlipHorizontal));

    public static readonly StyledProperty<bool> ViewFillProperty =
        AvaloniaProperty.Register<CollagePreview, bool>(nameof(ViewFill));

    public static readonly StyledProperty<int> SelectedIndexProperty =
        AvaloniaProperty.Register<CollagePreview, int>(nameof(SelectedIndex), -1);

    /// <summary>拖放悬停的格子序号，-1 表示无。渲染时高亮该格子。</summary>
    public static readonly StyledProperty<int> DropTargetIndexProperty =
        AvaloniaProperty.Register<CollagePreview, int>(nameof(DropTargetIndex), -1);

    private static readonly IBrush ShadowBrush = new SolidColorBrush(Colors.Transparent);
    private static readonly IBrush BorderBrush = new SolidColorBrush(Color.Parse("#DADDE5"));
    private static readonly IPen BorderPen = new Pen(BorderBrush, 1);
    private static readonly IPen SelectedPen = new Pen(new SolidColorBrush(Color.Parse("#4C7EF3")), 2.5);
    private static readonly IBrush SelectedGlowBrush = new SolidColorBrush(Color.FromArgb(28, 76, 126, 243));
    private static readonly IBrush DropFillBrush = new SolidColorBrush(Color.FromArgb(70, 76, 126, 243));
    private static readonly IPen DropPen = new Pen(new SolidColorBrush(Color.Parse("#4C7EF3")), 2,
        new DashStyle(new double[] { 6, 4 }, 0));

    // 选中格子右上角的删除按钮（只画在预览上，不进入导出结果）。
    private const double DeleteButtonRadius = 12;
    private static readonly IBrush DeleteButtonBrush = new SolidColorBrush(Color.FromArgb(190, 92, 98, 114));
    private static readonly IBrush DeleteButtonHoverBrush = new SolidColorBrush(Color.Parse("#FF6B81"));
    private static readonly IPen DeleteXPen = new Pen(Brushes.White, 2, lineCap: PenLineCap.Round);

    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor WestEastCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor NorthSouthCursor = new(StandardCursorType.SizeNorthSouth);

    private static readonly IPen DividerPen = new Pen(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), 1.5);
    private static readonly IBrush DividerGripBrush = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255));

    static CollagePreview()
    {
        AffectsRender<CollagePreview>(SceneProperty, ViewZoomProperty, ViewRotationProperty,
            FlipHorizontalProperty, ViewFillProperty, SelectedIndexProperty, DropTargetIndexProperty);
    }

    public CollageScene? Scene
    {
        get => GetValue(SceneProperty);
        set => SetValue(SceneProperty, value);
    }

    public double ViewZoom
    {
        get => GetValue(ViewZoomProperty);
        set => SetValue(ViewZoomProperty, value);
    }

    public double ViewRotation
    {
        get => GetValue(ViewRotationProperty);
        set => SetValue(ViewRotationProperty, value);
    }

    public bool FlipHorizontal
    {
        get => GetValue(FlipHorizontalProperty);
        set => SetValue(FlipHorizontalProperty, value);
    }

    public bool ViewFill
    {
        get => GetValue(ViewFillProperty);
        set => SetValue(ViewFillProperty, value);
    }

    /// <summary>当前选中的图片序号，-1 表示未选中。用于预览高亮，不参与导出。</summary>
    public int SelectedIndex
    {
        get => GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    /// <summary>拖放悬停的格子序号，-1 表示无。</summary>
    public int DropTargetIndex
    {
        get => GetValue(DropTargetIndexProperty);
        set => SetValue(DropTargetIndexProperty, value);
    }

    /// <summary>点击预览中的图片时触发。</summary>
    public event EventHandler<int>? ImageSelected;

    /// <summary>拖动预览中的图片时持续触发，携带新的偏移值。</summary>
    public event EventHandler<ImageOffsetChangedEventArgs>? ImageOffsetChanged;

    /// <summary>在图片上单击右键时触发，携带图片序号。</summary>
    public event EventHandler<int>? ImageRightClicked;

    /// <summary>把一张图拖到另一张图片的格子上松手时触发。</summary>
    public event EventHandler<ImageSwapEventArgs>? ImageSwapRequested;

    /// <summary>点击选中图片右上角的 X 删除按钮时触发，携带图片序号。</summary>
    public event EventHandler<int>? ImageDeleteRequested;

    /// <summary>拖动格子分隔线调整大小后触发。</summary>
    public event EventHandler<CellLayoutChangedEventArgs>? CellLayoutChanged;

    private DragState? _drag;
    private DividerDragState? _dividerDrag;
    private Point _pressPoint;
    private double _pressOffsetX;
    private double _pressOffsetY;
    private int _dropTargetIndex = -1;
    private int _flashIndex = -1;
    private bool _hoverDeleteButton;
    private DividerHit? _hoverDivider;
    private readonly DispatcherTimer _flashTimer;

    public CollagePreview()
    {
        ClipToBounds = true;

        // 右键更换图片时的确认高亮，短暂显示后自动消失。
        _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _flashTimer.Tick += (_, _) => SetFlash(-1);
    }

    public override void Render(DrawingContext context)
    {
        var scene = Scene;
        if (scene is null || !TryGetCanvas(scene, out var canvas, out var matrix)) return;

        var cellsLookup = BuildCells(scene, canvas);
        const double corner = 7;

        using (context.PushTransform(matrix))
        {
            var shadow = new BoxShadows(new BoxShadow
            {
                OffsetY = 10,
                Blur = 34,
                Color = Color.FromArgb(46, 24, 30, 44)
            });
            context.DrawRectangle(ShadowBrush, null, canvas, corner, corner, shadow);

            using (context.PushClip(new RoundedRect(canvas, corner)))
                CollageRenderer.Render(context, canvas, scene);

            // 选中框只画在预览上，不进入 CollageRenderer，因此不会写入导出结果。
            if (SelectedIndex >= 0)
            {
                foreach (var cell in BuildCells(scene, canvas))
                {
                    if (cell.Index != SelectedIndex) continue;
                    var rect = new Rect(cell.Bounds.X + canvas.X, cell.Bounds.Y + canvas.Y,
                        cell.Bounds.Width, cell.Bounds.Height);
                    var rounded = new RoundedRect(rect, cell.CornerRadius);
                    context.FillRectangle(SelectedGlowBrush, rect, (float)cell.CornerRadius);
                    context.DrawRectangle(null, SelectedPen, rounded);

                    // 四角手柄，暗示该图可被拖动微调。
                    const double handle = 7;
                    foreach (var p in new[]
                             {
                                 rect.TopLeft, new Point(rect.Right, rect.Top),
                                 new Point(rect.Left, rect.Bottom), rect.BottomRight
                             })
                    {
                        context.FillRectangle(Brushes.White,
                            new Rect(p.X - handle / 2, p.Y - handle / 2, handle, handle),
                            2);
                        context.DrawRectangle(SelectedPen,
                            new Rect(p.X - handle / 2, p.Y - handle / 2, handle, handle), 2);
                    }

                    // 右上角删除按钮：点击或触摸即删除该格图片。
                    var deleteCenter = GetDeleteButtonCenter(rect);
                    var deleteRect = new Rect(
                        deleteCenter.X - DeleteButtonRadius, deleteCenter.Y - DeleteButtonRadius,
                        DeleteButtonRadius * 2, DeleteButtonRadius * 2);
                    context.DrawGeometry(
                        _hoverDeleteButton ? DeleteButtonHoverBrush : DeleteButtonBrush,
                        null,
                        new EllipseGeometry(deleteRect));
                    const double arm = 4.5;
                    context.DrawLine(DeleteXPen,
                        new Point(deleteCenter.X - arm, deleteCenter.Y - arm),
                        new Point(deleteCenter.X + arm, deleteCenter.Y + arm));
                    context.DrawLine(DeleteXPen,
                        new Point(deleteCenter.X + arm, deleteCenter.Y - arm),
                        new Point(deleteCenter.X - arm, deleteCenter.Y + arm));
                    break;
                }
            }

            // 拖动交换目标格 / 右键更换确认的高亮：只画在预览上，不进入导出结果。
            int highlight = DropTargetIndex >= 0
                ? DropTargetIndex
                : (_flashIndex >= 0 ? _flashIndex : _dropTargetIndex);
            if (highlight >= 0)
            {
                foreach (var cell in BuildCells(scene, canvas))
                {
                    if (cell.Index != highlight) continue;
                    var rect = new Rect(cell.Bounds.X + canvas.X, cell.Bounds.Y + canvas.Y,
                        cell.Bounds.Width, cell.Bounds.Height);
                    context.FillRectangle(DropFillBrush, rect, (float)cell.CornerRadius);
                    context.DrawRectangle(null, DropPen,
                        new RoundedRect(rect.Deflate(2), Math.Max(0, cell.CornerRadius - 2)));
                    break;
                }
            }

            // 格子分隔线的拖动把手：只在悬停/拖动时显示，不进入导出结果。
            // 拖动时整条线上的所有联动分隔线都显示把手，直观提示整行/整列一起调整。
            if (_dividerDrag is { } activeDrag)
            {
                foreach (var pair in activeDrag.Pairs)
                {
                    if (pair.First >= cellsLookup.Count || pair.Second >= cellsLookup.Count) continue;
                    var ra = cellsLookup[pair.First].Bounds;
                    var rb = cellsLookup[pair.Second].Bounds;
                    var grip = activeDrag.Vertical
                        ? new Rect((ra.Right + rb.Left) / 2 + canvas.X - 2,
                            (Math.Max(ra.Top, rb.Top) + Math.Min(ra.Bottom, rb.Bottom)) / 2 + canvas.Y - 14, 4, 28)
                        : new Rect((Math.Max(ra.Left, rb.Left) + Math.Min(ra.Right, rb.Right)) / 2 + canvas.X - 14,
                            (ra.Bottom + rb.Top) / 2 + canvas.Y - 2, 28, 4);
                    context.FillRectangle(DividerGripBrush, grip, 2);
                }
            }
            else if (_hoverDivider is { } divider && scene.Images.Count > 1)
            {
                var a = cellsLookup[divider.First];
                var b = cellsLookup[divider.Second];
                var ra = new Rect(a.Bounds.X + canvas.X, a.Bounds.Y + canvas.Y, a.Bounds.Width, a.Bounds.Height);
                var rb = new Rect(b.Bounds.X + canvas.X, b.Bounds.Y + canvas.Y, b.Bounds.Width, b.Bounds.Height);
                var grip = divider.Vertical
                    ? new Rect((ra.Right + rb.Left) / 2 - 2, divider.Center.Y + canvas.Y - 14, 4, 28)
                    : new Rect(divider.Center.X + canvas.X - 14, (ra.Bottom + rb.Top) / 2 - 2, 28, 4);
                context.FillRectangle(DividerGripBrush, grip, 2);
            }

            context.DrawRectangle(null, BorderPen, canvas, corner, corner);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        var point = e.GetCurrentPoint(this);

        if (point.Properties.IsRightButtonPressed)
        {
            var rightHit = HitTest(e.GetPosition(this));
            if (rightHit is not null)
            {
                SetFlash(rightHit.Index);
                _flashTimer.Stop();
                _flashTimer.Start();
                ImageRightClicked?.Invoke(this, rightHit.Index);
                e.Handled = true;
            }
            return;
        }

        if (!point.Properties.IsLeftButtonPressed) return;

        // 优先处理选中格子右上角的删除按钮，不触发图片拖动。
        if (HitTestDeleteButton(e.GetPosition(this)))
        {
            SetHoverDeleteButton(false);
            ImageDeleteRequested?.Invoke(this, SelectedIndex);
            e.Handled = true;
            return;
        }

        // 优先处理格子分隔线：拖动可调整相邻两格大小。
        var divider = HitTestDivider(e.GetPosition(this));
        if (divider is not null)
        {
            _dividerDrag = CreateDividerDragState(divider, e.GetPosition(this));
            e.Pointer.Capture(this);
            e.Handled = true;
            SetHoverDivider(divider);
            return;
        }

        var hit = HitTest(e.GetPosition(this));
        if (hit is null) return;

        var image = Scene!.Images[hit.Index];
        _pressOffsetX = image.OffsetX;
        _pressOffsetY = image.OffsetY;
        _pressPoint = e.GetPosition(this);
        _drag = hit;

        ImageSelected?.Invoke(this, hit.Index);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (_dividerDrag is { } dividerDrag)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                EndDividerDrag(e);
                return;
            }

            Point now = e.GetPosition(this);
            double delta = dividerDrag.Vertical
                ? now.X - dividerDrag.Start.X
                : now.Y - dividerDrag.Start.Y;

            if (ApplyDividerResize(dividerDrag, delta))
                e.Handled = true;
            return;
        }

        if (_drag is { } drag)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                EndDrag(e);
                return;
            }

            // 把屏幕坐标逆变换回画布坐标，保证缩放 / 旋转 / 翻转后拖动方向依然正确。
            Point now = e.GetPosition(this).Transform(drag.Inverse);
            Point start = _pressPoint.Transform(drag.Inverse);
            double dx = (now.X - start.X) / Math.Max(1, drag.Cell.Width);
            double dy = (now.Y - start.Y) / Math.Max(1, drag.Cell.Height);

            // 边缘保护：任一侧到达图片边缘（即图片仍完全盖住格子）就停止，不留白。
            var (maxX, maxY) = GetCoverLimits(drag.Index, drag.Cell);
            ImageOffsetChanged?.Invoke(this, new ImageOffsetChangedEventArgs(
                drag.Index,
                Math.Clamp(_pressOffsetX + dx, -maxX, maxX),
                Math.Clamp(_pressOffsetY + dy, -maxY, maxY)));

            // 拖到其他图片的格子上时高亮，作为交换位置的目标提示。
            var target = HitTest(e.GetPosition(this));
            SetDropTarget(target is not null && target.Index != drag.Index ? target.Index : -1);
            e.Handled = true;
            return;
        }

        var position = e.GetPosition(this);
        bool overDelete = HitTestDeleteButton(position);
        SetHoverDeleteButton(overDelete);
        var divider = overDelete ? null : HitTestDivider(position);
        SetHoverDivider(divider);
        Cursor = overDelete ? HandCursor
            : divider is not null ? (divider.Vertical ? WestEastCursor : NorthSouthCursor)
            : HitTest(position) is not null ? MoveCursor
            : Cursor.Default;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHoverDeleteButton(false);
        SetHoverDivider(null);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_dividerDrag is not null)
        {
            EndDividerDrag(e);
            return;
        }

        // 松手时若停在另一张图片的格子上，则撤销本次偏移并交换两张图的位置。
        if (_drag is { } drag)
        {
            var target = HitTest(e.GetPosition(this));
            if (target is not null && target.Index != drag.Index)
            {
                ImageOffsetChanged?.Invoke(this, new ImageOffsetChangedEventArgs(
                    drag.Index, _pressOffsetX, _pressOffsetY));
                ImageSwapRequested?.Invoke(this, new ImageSwapEventArgs(drag.Index, target.Index));
            }
        }

        EndDrag(e);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _drag = null;
        _dividerDrag = null;
        SetDropTarget(-1);
        SetHoverDivider(null);
    }

    private void EndDrag(PointerEventArgs e)
    {
        if (_drag is null) return;
        _drag = null;
        SetDropTarget(-1);
        if (ReferenceEquals(e.Pointer.Captured, this)) e.Pointer.Capture(null);
    }

    private void SetDropTarget(int index)
    {
        if (_dropTargetIndex == index) return;
        _dropTargetIndex = index;
        InvalidateVisual();
    }

    /// <summary>设置右键确认高亮的图片序号（-1 为取消）。</summary>
    private void SetFlash(int index)
    {
        if (_flashIndex == index) return;
        _flashIndex = index;
        InvalidateVisual();
    }

    /// <summary>计算指定图片在其格子内不露边（完全盖住格子）的最大偏移幅度。</summary>
    private (double MaxX, double MaxY) GetCoverLimits(int index, Rect cell)
    {
        var scene = Scene;
        if (scene is null || index < 0 || index >= scene.Images.Count)
            return (CollageImage.MaxOffset, CollageImage.MaxOffset);
        var image = scene.Images[index];
        return CollageRenderer.GetCoverLimits(image.Bitmap, image.Zoom, cell, scene.FillMode);
    }

    /// <summary>选中格子右上角删除按钮的圆心（画布坐标系）。</summary>
    private static Point GetDeleteButtonCenter(Rect cellRect) =>
        new(cellRect.Right - 14, cellRect.Top + 14);

    /// <summary>判断控件坐标下的点是否落在选中格子的删除按钮上。</summary>
    private bool HitTestDeleteButton(Point point)
    {
        var scene = Scene;
        if (scene is null || SelectedIndex < 0
            || !TryGetCanvas(scene, out var canvas, out var matrix)) return false;

        foreach (var cell in BuildCells(scene, canvas))
        {
            if (cell.Index != SelectedIndex) continue;
            var rect = new Rect(cell.Bounds.X + canvas.X, cell.Bounds.Y + canvas.Y,
                cell.Bounds.Width, cell.Bounds.Height);
            var center = GetDeleteButtonCenter(rect).Transform(matrix);
            double scale = Math.Sqrt(matrix.M11 * matrix.M11 + matrix.M12 * matrix.M12);
            double radius = DeleteButtonRadius * Math.Max(0.1, scale) + 2;
            double dx = point.X - center.X;
            double dy = point.Y - center.Y;
            return dx * dx + dy * dy <= radius * radius;
        }
        return false;
    }

    private void SetHoverDeleteButton(bool value)
    {
        if (_hoverDeleteButton == value) return;
        _hoverDeleteButton = value;
        InvalidateVisual();
    }

    /// <summary>命中指定坐标下的格子序号（含占位格），供拖放换图使用。</summary>
    public int HitTestCellIndex(Point point)
    {
        var scene = Scene;
        if (scene is null || !TryGetCanvas(scene, out var canvas, out var matrix)) return -1;

        var relative = point.Transform(matrix.Invert());
        relative = new Point(relative.X - canvas.X, relative.Y - canvas.Y);

        foreach (var cell in BuildCells(scene, canvas))
        {
            if (cell.Bounds.Contains(relative)) return cell.Index;
        }
        return -1;
    }

    private DragState? HitTest(Point point)
    {
        var scene = Scene;
        if (scene is null || !TryGetCanvas(scene, out var canvas, out var matrix)) return null;

        var inverse = matrix.Invert();
        Point local = point.Transform(inverse);
        var relative = new Point(local.X - canvas.X, local.Y - canvas.Y);

        foreach (var cell in BuildCells(scene, canvas))
        {
            if (cell.Index < 0 || cell.Index >= scene.Images.Count) continue;
            if (scene.Images[cell.Index].IsPlaceholder) continue;
            if (cell.Bounds.Contains(relative)) return new DragState(cell.Index, cell.Bounds, inverse);
        }

        return null;
    }

    private static IReadOnlyList<LayoutCell> BuildCells(CollageScene scene, Rect canvas)
    {
        double scale = scene.BaseWidth > 0 ? canvas.Width / scene.BaseWidth : 1;
        return LayoutEngine.Build(scene.Spec, scene.Images.Count, canvas.Size,
            scene.Gap * scale, scene.Padding * scale, scene.CornerRadius * scale);
    }

    private bool TryGetCanvas(CollageScene scene, out Rect canvas, out Matrix matrix)
    {
        canvas = default;
        matrix = Matrix.Identity;

        double availableWidth = Bounds.Width;
        double availableHeight = Bounds.Height;
        if (availableWidth <= 20 || availableHeight <= 20) return false;

        const double margin = 30;
        double aspect = scene.AspectRatio > 0 ? scene.AspectRatio : 1;
        double width = Math.Max(1, availableWidth - margin * 2);
        double height = width / aspect;
        if (height > availableHeight - margin * 2)
        {
            height = Math.Max(1, availableHeight - margin * 2);
            width = height * aspect;
        }

        if (ViewFill)
        {
            double fillScale = Math.Max(
                (availableWidth - margin * 2) / width,
                (availableHeight - margin * 2) / height);
            width *= fillScale;
            height *= fillScale;
        }

        canvas = new Rect((availableWidth - width) / 2, (availableHeight - height) / 2, width, height);

        double zoom = Math.Clamp(ViewZoom, 0.2, 4);
        var center = canvas.Center;
        matrix = Matrix.CreateTranslation(-center.X, -center.Y)
                 * Matrix.CreateScale(FlipHorizontal ? -zoom : zoom, zoom)
                 * Matrix.CreateRotation(ViewRotation * Math.PI / 180)
                 * Matrix.CreateTranslation(center.X, center.Y);
        return true;
    }

    // ============ 格子分隔线拖动 ============

    /// <summary>命中一对相邻格子的分隔线。Center 为画布内坐标（未加 canvas.X/Y）。</summary>
    private DividerHit? HitTestDivider(Point point)
    {
        var scene = Scene;
        if (scene is null || scene.Images.Count < 2
            || !TryGetCanvas(scene, out var canvas, out var matrix)) return null;

        var relative = point.Transform(matrix.Invert());
        relative = new Point(relative.X - canvas.X, relative.Y - canvas.Y);

        var cells = BuildCells(scene, canvas);
        const double tolerance = 9;

        for (int i = 0; i < cells.Count; i++)
        {
            for (int j = i + 1; j < cells.Count; j++)
            {
                var a = cells[i].Bounds;
                var b = cells[j].Bounds;

                // 竖向分隔线：左右相邻，且纵向有明显重叠区间。
                double overlapTop = Math.Max(a.Top, b.Top);
                double overlapBottom = Math.Min(a.Bottom, b.Bottom);
                if (overlapBottom - overlapTop > 24)
                {
                    bool adjacent = Math.Abs(a.Right - b.Left) < tolerance
                                    || Math.Abs(b.Right - a.Left) < tolerance;
                    if (adjacent)
                    {
                        double x = (a.Right + b.Left) / 2;
                        if (Math.Abs(b.Right - a.Left) < Math.Abs(a.Right - b.Left)) x = (b.Right + a.Left) / 2;
                        if (relative.Y >= overlapTop && relative.Y <= overlapBottom
                            && Math.Abs(relative.X - x) < tolerance)
                        {
                            return new DividerHit(i, j, true,
                                new Point(x, relative.Y));
                        }
                    }
                }

                // 横向分隔线：上下相邻，且横向有明显重叠区间。
                double overlapLeft = Math.Max(a.Left, b.Left);
                double overlapRight = Math.Min(a.Right, b.Right);
                if (overlapRight - overlapLeft > 24)
                {
                    bool adjacent = Math.Abs(a.Bottom - b.Top) < tolerance
                                    || Math.Abs(b.Bottom - a.Top) < tolerance;
                    if (adjacent)
                    {
                        double y = (a.Bottom + b.Top) / 2;
                        if (Math.Abs(b.Bottom - a.Top) < Math.Abs(a.Bottom - b.Top)) y = (b.Bottom + a.Top) / 2;
                        if (relative.X >= overlapLeft && relative.X <= overlapRight
                            && Math.Abs(relative.Y - y) < tolerance)
                        {
                            return new DividerHit(i, j, false,
                                new Point(relative.X, y));
                        }
                    }
                }
            }
        }
        return null;
    }

    /// <summary>按拖动距离同步调整整条分隔线上的所有格对，并广播新的归一化矩形。</summary>
    private bool ApplyDividerResize(DividerDragState drag, double screenDelta)
    {
        var scene = Scene;
        if (scene is null || !TryGetCanvas(scene, out var canvas, out var matrix)) return false;

        // 屏幕拖动量换算为画布坐标增量（缩放 / 旋转 / 翻转后仍正确）。
        double scale = Math.Sqrt(matrix.M11 * matrix.M11 + matrix.M12 * matrix.M12);
        if (scale < 0.01) return false;
        double canvasDelta = screenDelta / scale;
        double axis = drag.Vertical ? canvas.Width : canvas.Height;
        var startRects = drag.StartRects;
        var pairs = drag.Pairs;
        if (pairs.Count == 0) return false;

        // 所有格对使用同一个有效位移，保证整行 / 整列一起移动、不会出现错位空白。
        // 取各格对允许范围的公共交集，尺寸小的那对先到极限时整行一起停。
        double minSide = Math.Max(24, axis * 0.06);
        double lo = double.NegativeInfinity;
        double hi = double.PositiveInfinity;
        foreach (var p in pairs)
        {
            lo = Math.Max(lo, minSide - p.StartFirstSize);
            hi = Math.Min(hi, p.StartFirstSize + p.StartSecondSize - minSide);
        }
        if (hi < lo) return false;
        double effective = Math.Clamp(canvasDelta, lo, hi);

        var rects = startRects.ToList();
        foreach (var p in pairs)
        {
            if (p.First >= rects.Count || p.Second >= rects.Count) continue;

            double firstSize = p.StartFirstSize + effective;
            double secondSize = p.StartSecondSize - effective;

            var ra = new Rect(startRects[p.First].X * canvas.Width,
                startRects[p.First].Y * canvas.Height,
                startRects[p.First].Width * canvas.Width,
                startRects[p.First].Height * canvas.Height);
            var rb = new Rect(startRects[p.Second].X * canvas.Width,
                startRects[p.Second].Y * canvas.Height,
                startRects[p.Second].Width * canvas.Width,
                startRects[p.Second].Height * canvas.Height);

            if (drag.Vertical)
            {
                // 左格起点不动，右格终点不动，中间边界按同一位移移动。
                double bX = ra.Left + firstSize + p.Gap;
                rects[p.First] = new Rect(ra.Left / canvas.Width, ra.Top / canvas.Height,
                    firstSize / canvas.Width, ra.Height / canvas.Height);
                rects[p.Second] = new Rect(bX / canvas.Width, rb.Top / canvas.Height,
                    secondSize / canvas.Width, rb.Height / canvas.Height);
            }
            else
            {
                double bY = ra.Top + firstSize + p.Gap;
                rects[p.First] = new Rect(ra.Left / canvas.Width, ra.Top / canvas.Height,
                    ra.Width / canvas.Width, firstSize / canvas.Height);
                rects[p.Second] = new Rect(rb.Left / canvas.Width, bY / canvas.Height,
                    rb.Width / canvas.Width, secondSize / canvas.Height);
            }
        }

        CellLayoutChanged?.Invoke(this, new CellLayoutChangedEventArgs(rects));
        return true;
    }

    private static Rect Normalize(Rect r, Rect canvas) =>
        new(r.X / Math.Max(1, canvas.Width), r.Y / Math.Max(1, canvas.Height),
            r.Width / Math.Max(1, canvas.Width), r.Height / Math.Max(1, canvas.Height));

    private void EndDividerDrag(PointerEventArgs e)
    {
        if (_dividerDrag is null) return;
        _dividerDrag = null;
        if (ReferenceEquals(e.Pointer.Captured, this)) e.Pointer.Capture(null);
    }

    private void SetHoverDivider(DividerHit? value)
    {
        if (_hoverDivider == value) return;
        _hoverDivider = value;
        InvalidateVisual();
    }

    private sealed record DividerHit(int First, int Second, bool Vertical, Point Center);

    /// <summary>同一条分隔线上需要联动的一对格子；First 始终是左/上侧，Second 是右/下侧。</summary>
    private sealed record DividerPair(
        int First, int Second, double StartFirstSize, double StartSecondSize, double Gap);

    private sealed record DividerDragState(
        DividerHit Hit, Point Start, IReadOnlyList<Rect> StartRects, IReadOnlyList<DividerPair> Pairs)
    {
        public bool Vertical => Hit.Vertical;
    }

    /// <summary>
    /// 按下分隔线时快照所有格子矩形，并找出所有与这条线重合的相邻格对。
    /// 拖动时这些格对同步变化，整行 / 整列保持对齐，不会留下空白。
    /// </summary>
    private DividerDragState? CreateDividerDragState(DividerHit hit, Point start)
    {
        var scene = Scene;
        if (scene is null || !TryGetCanvas(scene, out var canvas, out var matrix)) return null;

        var cells = BuildCells(scene, canvas);
        if (hit.First >= cells.Count || hit.Second >= cells.Count) return null;

        var hitFirst = cells[hit.First].Bounds;
        var hitSecond = cells[hit.Second].Bounds;
        bool hitFirstOnStart = hit.Vertical ? hitFirst.Left < hitSecond.Left : hitFirst.Top < hitSecond.Top;

        // 这条分隔线沿调整方向的画布坐标。
        double line = hit.Vertical
            ? (hitFirstOnStart ? hitFirst.Right : hitFirst.Left)
            : (hitFirstOnStart ? hitFirst.Bottom : hitFirst.Top);

        var rects = cells.Select(c => Normalize(c.Bounds, canvas)).ToList();
        var pairs = new List<DividerPair>();
        const double tolerance = 6;

        for (int i = 0; i < cells.Count; i++)
        {
            for (int j = i + 1; j < cells.Count; j++)
            {
                var a = cells[i].Bounds;
                var b = cells[j].Bounds;

                if (hit.Vertical)
                {
                    double overlapTop = Math.Max(a.Top, b.Top);
                    double overlapBottom = Math.Min(a.Bottom, b.Bottom);
                    if (overlapBottom - overlapTop <= 24) continue;

                    if (Math.Abs(a.Right - line) < tolerance && Math.Abs(b.Left - line) < tolerance)
                        pairs.Add(MakePair(i, j, a, b, true));
                    else if (Math.Abs(b.Right - line) < tolerance && Math.Abs(a.Left - line) < tolerance)
                        pairs.Add(MakePair(j, i, b, a, true));
                }
                else
                {
                    double overlapLeft = Math.Max(a.Left, b.Left);
                    double overlapRight = Math.Min(a.Right, b.Right);
                    if (overlapRight - overlapLeft <= 24) continue;

                    if (Math.Abs(a.Bottom - line) < tolerance && Math.Abs(b.Top - line) < tolerance)
                        pairs.Add(MakePair(i, j, a, b, false));
                    else if (Math.Abs(b.Bottom - line) < tolerance && Math.Abs(a.Top - line) < tolerance)
                        pairs.Add(MakePair(j, i, b, a, false));
                }
            }
        }

        // 理论上被拖动的那对一定在内；兜底避免容差导致空列表。
        if (pairs.Count == 0)
        {
            int first = hitFirstOnStart ? hit.First : hit.Second;
            int second = hitFirstOnStart ? hit.Second : hit.First;
            pairs.Add(MakePair(first, second,
                first == hit.First ? hitFirst : hitSecond,
                second == hit.Second ? hitSecond : hitFirst, hit.Vertical));
        }

        return new DividerDragState(hit, start, rects, pairs);
    }

    private static DividerPair MakePair(int first, int second, Rect a, Rect b, bool vertical)
    {
        double gap = Math.Max(0, vertical ? b.Left - a.Right : b.Top - a.Bottom);
        return new DividerPair(first, second,
            vertical ? a.Width : a.Height,
            vertical ? b.Width : b.Height,
            gap);
    }

    private sealed record DragState(int Index, Rect Cell, Matrix Inverse);
}
