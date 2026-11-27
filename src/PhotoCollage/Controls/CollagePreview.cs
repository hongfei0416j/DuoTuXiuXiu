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

    private static readonly IBrush ShadowBrush = new SolidColorBrush(Colors.Transparent);
    private static readonly IBrush BorderBrush = new SolidColorBrush(Color.Parse("#DADDE5"));
    private static readonly IPen BorderPen = new Pen(BorderBrush, 1);
    private static readonly IPen SelectedPen = new Pen(new SolidColorBrush(Color.Parse("#4C7EF3")), 2);
    private static readonly IBrush DropFillBrush = new SolidColorBrush(Color.FromArgb(70, 76, 126, 243));
    private static readonly IPen DropPen = new Pen(new SolidColorBrush(Color.Parse("#4C7EF3")), 2,
        new DashStyle(new double[] { 6, 4 }, 0));
    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);

    static CollagePreview()
    {
        AffectsRender<CollagePreview>(SceneProperty, ViewZoomProperty, ViewRotationProperty,
            FlipHorizontalProperty, ViewFillProperty, SelectedIndexProperty);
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

    /// <summary>点击预览中的图片时触发。</summary>
    public event EventHandler<int>? ImageSelected;

    /// <summary>拖动预览中的图片时持续触发，携带新的偏移值。</summary>
    public event EventHandler<ImageOffsetChangedEventArgs>? ImageOffsetChanged;

    /// <summary>在图片上单击右键时触发，携带图片序号。</summary>
    public event EventHandler<int>? ImageRightClicked;

    /// <summary>把一张图拖到另一张图片的格子上松手时触发。</summary>
    public event EventHandler<ImageSwapEventArgs>? ImageSwapRequested;

    private DragState? _drag;
    private Point _pressPoint;
    private double _pressOffsetX;
    private double _pressOffsetY;
    private int _dropTargetIndex = -1;
    private int _flashIndex = -1;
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
                    context.DrawRectangle(null, SelectedPen,
                        new RoundedRect(rect, cell.CornerRadius));
                    break;
                }
            }

            // 拖动交换目标格 / 右键更换确认的高亮：只画在预览上，不进入导出结果。
            int highlight = _flashIndex >= 0 ? _flashIndex : _dropTargetIndex;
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

        Cursor = HitTest(e.GetPosition(this)) is not null ? MoveCursor : Cursor.Default;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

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
        SetDropTarget(-1);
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

    private sealed record DragState(int Index, Rect Cell, Matrix Inverse);
}
