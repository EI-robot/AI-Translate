using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace AITranslate.Desktop.Views;

public sealed partial class ScreenCaptureOverlayWindow : Window
{
    private const int MinimumSelectionPixels = 4;

    private readonly TaskCompletionSource<PixelRect?> _selectionTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly PixelRect? _virtualBounds;
    private bool _isDragging;
    private Point _dragStartCanvas;
    private Point _dragStartWindow;

    public ScreenCaptureOverlayWindow()
    {
        InitializeComponent();
    }

    public ScreenCaptureOverlayWindow(PixelRect virtualBounds)
        : this()
    {
        _virtualBounds = virtualBounds;
        Position = virtualBounds.Position;
    }

    public async Task<PixelRect?> WaitForSelectionAsync(CancellationToken cancellationToken = default)
    {
        using var registration = cancellationToken.Register(() =>
        {
            Dispatcher.UIThread.Post(() => CompleteAndClose(null));
        });

        return await _selectionTcs.Task.ConfigureAwait(false);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (_virtualBounds is { Width: > 0, Height: > 0 } bounds)
        {
            var scaling = RenderScaling > 0 ? RenderScaling : 1.0;
            Position = bounds.Position;
            Width = bounds.Width / scaling;
            Height = bounds.Height / scaling;
        }
        else if (Screens.All.Count > 0)
        {
            var minX = Screens.All.Min(s => s.Bounds.X);
            var minY = Screens.All.Min(s => s.Bounds.Y);
            var maxX = Screens.All.Max(s => s.Bounds.Right);
            var maxY = Screens.All.Max(s => s.Bounds.Bottom);
            var scaling = RenderScaling > 0 ? RenderScaling : 1.0;

            Position = new PixelPoint(minX, minY);
            Width = (maxX - minX) / scaling;
            Height = (maxY - minY) / scaling;
        }

        Activate();
        Focus();
    }

    protected override void OnClosed(EventArgs e)
    {
        _selectionTcs.TrySetResult(null);
        base.OnClosed(e);
    }

    private void OnOverlayKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CompleteAndClose(null);
        }
    }

    private void OnOverlayPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(OverlayCanvas);
        if (point.Properties.IsRightButtonPressed)
        {
            e.Handled = true;
            CompleteAndClose(null);
            return;
        }

        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        _isDragging = true;
        _dragStartCanvas = point.Position;
        _dragStartWindow = e.GetPosition(this);
        e.Pointer.Capture(OverlayCanvas);
        UpdateSelectionVisual(_dragStartCanvas, _dragStartCanvas);
        e.Handled = true;
    }

    private void OnOverlayPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        var current = e.GetPosition(OverlayCanvas);
        UpdateSelectionVisual(_dragStartCanvas, current);
        e.Handled = true;
    }

    private void OnOverlayPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;

        var endWindow = e.GetPosition(this);
        var topLeftLogical = new Point(
            Math.Min(_dragStartWindow.X, endWindow.X),
            Math.Min(_dragStartWindow.Y, endWindow.Y));
        var bottomRightLogical = new Point(
            Math.Max(_dragStartWindow.X, endWindow.X),
            Math.Max(_dragStartWindow.Y, endWindow.Y));

        var topLeftScreen = this.PointToScreen(topLeftLogical);
        var bottomRightScreen = this.PointToScreen(bottomRightLogical);

        var x = Math.Min(topLeftScreen.X, bottomRightScreen.X);
        var y = Math.Min(topLeftScreen.Y, bottomRightScreen.Y);
        var width = Math.Abs(bottomRightScreen.X - topLeftScreen.X);
        var height = Math.Abs(bottomRightScreen.Y - topLeftScreen.Y);

        if (width < MinimumSelectionPixels || height < MinimumSelectionPixels)
        {
            CompleteAndClose(null);
            return;
        }

        CompleteAndClose(new PixelRect(x, y, width, height));
    }

    private void UpdateSelectionVisual(Point start, Point current)
    {
        var left = Math.Min(start.X, current.X);
        var top = Math.Min(start.Y, current.Y);
        var width = Math.Abs(current.X - start.X);
        var height = Math.Abs(current.Y - start.Y);

        Canvas.SetLeft(SelectionBorder, left);
        Canvas.SetTop(SelectionBorder, top);
        SelectionBorder.Width = width;
        SelectionBorder.Height = height;
        SelectionBorder.IsVisible = true;

        var scaling = RenderScaling > 0 ? RenderScaling : 1.0;
        var pixelWidth = Math.Max(1, (int)Math.Round(width * scaling));
        var pixelHeight = Math.Max(1, (int)Math.Round(height * scaling));
        DimensionText.Text = $"{pixelWidth} × {pixelHeight} px";

        var badgeTop = top >= 30 ? top - 28 : top + height + 6;
        Canvas.SetLeft(DimensionBadge, left);
        Canvas.SetTop(DimensionBadge, badgeTop);
        DimensionBadge.IsVisible = true;
    }

    private void CompleteAndClose(PixelRect? selection)
    {
        _selectionTcs.TrySetResult(selection);
        if (IsVisible)
        {
            Close();
        }
    }
}
