using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using DuoTuXiuXiu.Controls;
using DuoTuXiuXiu.ViewModels;

namespace DuoTuXiuXiu.Views;

public partial class MainWindow : Window
{
    private ImageItemViewModel? _dragItem;
    private Point _pressPoint;
    private bool _dragging;

    private static readonly string[] ResizeHandleNames =
    {
        "ResizeNorth", "ResizeSouth", "ResizeWest", "ResizeEast",
        "ResizeNorthWest", "ResizeNorthEast", "ResizeSouthWest", "ResizeSouthEast"
    };

    private readonly List<Control> _resizeHandles = new();

    public MainWindow()
    {
        InitializeComponent();

        // 收集边缘热区，最大化 / 最小化时统一关闭，避免误触发缩放。
        foreach (var name in ResizeHandleNames)
        {
            if (this.FindControl<Control>(name) is { } handle)
                _resizeHandles.Add(handle);
        }

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        PreviewControl.ImageSelected += (_, index) =>
        {
            if (DataContext is MainWindowViewModel vm) vm.SelectImageAt(index);
        };
        PreviewControl.ImageOffsetChanged += (_, args) =>
        {
            if (DataContext is MainWindowViewModel vm)
                vm.SetImageOffset(args.Index, args.OffsetX, args.OffsetY);
        };
        PreviewControl.ImageSwapRequested += (_, args) =>
        {
            if (DataContext is MainWindowViewModel vm)
                vm.SwapImages(args.FromIndex, args.ToIndex);
        };
        PreviewControl.ImageRightClicked += async (_, index) =>
        {
            if (DataContext is MainWindowViewModel vm)
            {
                vm.SelectImageAt(index);
                await vm.ReplaceImageAtAsync(index);
            }
        };
        PreviewControl.ImageDeleteRequested += (_, index) =>
        {
            if (DataContext is MainWindowViewModel vm) vm.RemoveImageAt(index);
        };
        PreviewControl.CellLayoutChanged += (_, args) =>
        {
            if (DataContext is MainWindowViewModel vm) vm.ApplyCustomCellRects(args.Rects);
        };
        PreviewControl.PointerWheelChanged += OnPreviewWheel;
    }

    // ============ 窗口拖拽 / 缩放 / 按钮 ============

    /// <summary>
    /// 标题栏按下：空白处拖动窗口，双击最大化 / 还原。
    /// 事件挂在外层 Border 而不是内部 Grid 上——Avalonia 里没有 Background 的
    /// Grid 空白区不参与命中测试，点击会落到父 Border，内部 Grid 收不到事件。
    /// </summary>
    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        // 标题栏上的按钮 / 下拉框保留各自的点击行为，不触发窗口拖动。
        if (e.Source is Visual source && IsInteractiveControl(source)) return;

        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        BeginMoveDrag(e);
    }

    /// <summary>按下点是否落在需要保留自身交互的控件上（含控件模板内部元素）。</summary>
    private static bool IsInteractiveControl(Visual source) =>
        source.FindAncestorOfType<Button>(true) is not null
        || source.FindAncestorOfType<ToggleButton>(true) is not null
        || source.FindAncestorOfType<ComboBox>(true) is not null
        || source.FindAncestorOfType<TextBox>(true) is not null
        || source.FindAncestorOfType<RadioButton>(true) is not null
        || source.FindAncestorOfType<CheckBox>(true) is not null
        || source.FindAncestorOfType<ToggleSwitch>(true) is not null
        || source.FindAncestorOfType<Slider>(true) is not null
        || source.FindAncestorOfType<ColorPicker>(true) is not null;

    /// <summary>四边 / 四角热区按下时启动系统原生缩放。</summary>
    private void ResizeHandle_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!CanResize || WindowState != WindowState.Normal) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (sender is not Control control || control.Tag is not string tag) return;
        if (!Enum.TryParse(tag, ignoreCase: true, out WindowEdge edge)) return;

        BeginResizeDrag(edge, e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == WindowStateProperty)
        {
            bool canResize = CanResize && WindowState == WindowState.Normal;
            foreach (var handle in _resizeHandles)
                handle.IsHitTestVisible = canResize;
        }
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e)
    {
        if (CanMinimize) WindowState = WindowState.Minimized;
    }

    private void OnMaximizeClick(object? sender, RoutedEventArgs e) => ToggleMaximize();

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        if (!CanMaximize) return;
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    // ============ 拖入图片 ============

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        e.DragEffects = DragDropEffects.Copy;

        // 拖到预览画布上时高亮目标格子，提示会替换该格子的图片。
        var point = e.GetPosition(PreviewControl);
        bool overPreview = point.X >= 0 && point.Y >= 0
            && point.X <= PreviewControl.Bounds.Width
            && point.Y <= PreviewControl.Bounds.Height;
        PreviewControl.DropTargetIndex = overPreview
            ? PreviewControl.HitTestCellIndex(point)
            : -1;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        int targetCell = PreviewControl.DropTargetIndex;
        PreviewControl.DropTargetIndex = -1;

        var files = e.DataTransfer.TryGetFiles();
        if (files is null) return;

        var paths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrEmpty(p))
            .Select(p => p!)
            .ToList();

        if (paths.Count == 0 || DataContext is not MainWindowViewModel vm) return;

        // 拖到某个格子上：用第一张文件替换该格子的图；其余文件继续追加。
        if (targetCell >= 0)
        {
            await vm.ReplaceImageFromFileAsync(targetCell, paths[0]);
            if (paths.Count > 1)
                await vm.AddPathsAsync(paths.Skip(1));
        }
        else
        {
            await vm.AddPathsAsync(paths);
        }
    }

    // ============ 缩略图拖动：条内排序 / 拖到预览换图 ============

    private void FilmStrip_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(FilmStrip).Properties.IsLeftButtonPressed) return;

        var item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true);
        if (item?.DataContext is not ImageItemViewModel image) return;

        _dragItem = image;
        _pressPoint = e.GetPosition(FilmStrip);
        _dragging = false;

        // 捕获指针，鼠标移出底片条后仍能继续拖动（排序或拖到预览换图）。
        e.Pointer.Capture(FilmStrip);
    }

    private void FilmStrip_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragItem is null) return;

        if (!e.GetCurrentPoint(FilmStrip).Properties.IsLeftButtonPressed)
        {
            ResetFilmDrag();
            return;
        }

        var position = e.GetPosition(FilmStrip);
        if (!_dragging)
        {
            var delta = position - _pressPoint;
            if (Math.Abs(delta.X) + Math.Abs(delta.Y) < 7) return;
            _dragging = true;
        }

        // 优先判断指针是否落在预览画布上：是则高亮目标格子，准备换图。
        var previewPoint = e.GetPosition(PreviewControl);
        if (previewPoint.X >= 0 && previewPoint.Y >= 0
            && previewPoint.X <= PreviewControl.Bounds.Width
            && previewPoint.Y <= PreviewControl.Bounds.Height)
        {
            PreviewControl.DropTargetIndex = PreviewControl.HitTestCellIndex(previewPoint);
            return;
        }

        PreviewControl.DropTargetIndex = -1;

        var hit = FilmStrip.InputHitTest(position) as Visual;
        var targetItem = hit?.FindAncestorOfType<ListBoxItem>(true);
        if (targetItem?.DataContext is not ImageItemViewModel target) return;
        if (ReferenceEquals(target, _dragItem)) return;
        if (DataContext is not MainWindowViewModel vm) return;

        int from = vm.Images.IndexOf(_dragItem);
        int to = vm.Images.IndexOf(target);
        if (from < 0 || to < 0) return;

        vm.MoveImage(from, to);
    }

    private void FilmStrip_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        int targetCell = PreviewControl.DropTargetIndex;
        if (_dragging && targetCell >= 0 && _dragItem is not null
            && DataContext is MainWindowViewModel vm)
        {
            int source = vm.Images.IndexOf(_dragItem);
            vm.ReplaceImageAtCell(source, targetCell);
        }

        ResetFilmDrag();
        if (ReferenceEquals(e.Pointer.Captured, FilmStrip)) e.Pointer.Capture(null);
    }

    private void FilmStrip_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => ResetFilmDrag();

    private void ResetFilmDrag()
    {
        _dragItem = null;
        _dragging = false;
        PreviewControl.DropTargetIndex = -1;
    }

    // ============ 预览滚轮缩放 ============

    private void OnPreviewWheel(object? sender, PointerWheelEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        // 向上滚放大、向下滚缩小，与主流看图 / 修图软件习惯一致。
        if (e.Delta.Y > 0) vm.ZoomInCommand.Execute(null);
        else if (e.Delta.Y < 0) vm.ZoomOutCommand.Execute(null);
        e.Handled = true;
    }
}
