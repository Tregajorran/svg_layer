using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Svg.Skia;

namespace SvgLayering.App.Controls;

public sealed class SvgCanvasControl : Control
{
    private const double PxPerMm = 96.0 / 25.4;

    private SKPicture? _picture;
    private Bitmap? _renderBitmap;
    private double _zoom = 1.0;
    private double _panX;
    private double _panY;
    private bool _isPanning;
    private Point _lastPanPoint;
    private bool _hasCustomView;
    private bool _bitmapDirty = true;

    private double _contentMinX;
    private double _contentMinY;
    private double _contentWidthPx = 1000;
    private double _contentHeightPx = 1000;

    public void SetSvg(string svgContent, double canvasWidthPx, double canvasHeightPx)
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(svgContent));
        var svg = new SKSvg();
        svg.Load(stream);

        _picture = svg.Picture;

        if (_picture is not null)
        {
            var bounds = _picture.CullRect;
            _contentMinX = bounds.Left;
            _contentMinY = bounds.Top;
            _contentWidthPx = bounds.Width > 0 ? bounds.Width : (canvasWidthPx > 0 ? canvasWidthPx : 1000);
            _contentHeightPx = bounds.Height > 0 ? bounds.Height : (canvasHeightPx > 0 ? canvasHeightPx : 1000);
        }
        else
        {
            _contentMinX = 0;
            _contentMinY = 0;
            _contentWidthPx = canvasWidthPx > 0 ? canvasWidthPx : 1000;
            _contentHeightPx = canvasHeightPx > 0 ? canvasHeightPx : 1000;
        }

        _hasCustomView = false;
        _bitmapDirty = true;

        ZoomToFit();
    }

    public void ZoomToFit()
    {
        var width = Math.Max(Bounds.Width, 1);
        var height = Math.Max(Bounds.Height, 1);

        if (_contentWidthPx <= 0 || _contentHeightPx <= 0)
        {
            _zoom = 1;
            _panX = -_contentMinX;
            _panY = -_contentMinY;
            _bitmapDirty = true;
            InvalidateVisual();
            return;
        }

        var fitZoomX = (width * 0.92) / _contentWidthPx;
        var fitZoomY = (height * 0.92) / _contentHeightPx;

        _zoom = Math.Clamp(Math.Min(fitZoomX, fitZoomY), 0.01, 500);
        RecenterInternal(width, height);
        _hasCustomView = true;
        _bitmapDirty = true;

        InvalidateVisual();
    }

    public void Recenter()
    {
        var width = Math.Max(Bounds.Width, 1);
        var height = Math.Max(Bounds.Height, 1);

        RecenterInternal(width, height);
        _bitmapDirty = true;

        InvalidateVisual();
    }

    private void RecenterInternal(double viewportWidth, double viewportHeight)
    {
        var contentCenterX = _contentMinX + (_contentWidthPx / 2.0);
        var contentCenterY = _contentMinY + (_contentHeightPx / 2.0);

        _panX = (viewportWidth / 2.0) - (contentCenterX * _zoom);
        _panY = (viewportHeight / 2.0) - (contentCenterY * _zoom);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (!_hasCustomView)
        {
            ZoomToFit();
        }
        else
        {
            _bitmapDirty = true;
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _isPanning = true;
            _lastPanPoint = e.GetPosition(this);
            e.Pointer.Capture(this);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        _isPanning = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (!_isPanning)
        {
            return;
        }

        var point = e.GetPosition(this);
        var dx = point.X - _lastPanPoint.X;
        var dy = point.Y - _lastPanPoint.Y;

        _panX += dx;
        _panY += dy;

        _lastPanPoint = point;
        _hasCustomView = true;
        _bitmapDirty = true;

        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);

        var mouse = e.GetPosition(this);
        var factor = e.Delta.Y > 0 ? 1.1 : 1.0 / 1.1;
        var newZoom = Math.Clamp(_zoom * factor, 0.01, 600);

        var worldX = (mouse.X - _panX) / _zoom;
        var worldY = (mouse.Y - _panY) / _zoom;

        _zoom = newZoom;
        _panX = mouse.X - (worldX * _zoom);
        _panY = mouse.Y - (worldY * _zoom);
        _hasCustomView = true;
        _bitmapDirty = true;

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        EnsureBitmap();

        if (_renderBitmap is null)
        {
            return;
        }

        context.DrawImage(
            _renderBitmap,
            sourceRect: new Rect(new Size(_renderBitmap.Size.Width, _renderBitmap.Size.Height)),
            destRect: new Rect(new Size(Bounds.Width, Bounds.Height)));
    }

    private void EnsureBitmap()
    {
        var width = Math.Max(1, (int)Bounds.Width);
        var height = Math.Max(1, (int)Bounds.Height);

        if (!_bitmapDirty && _renderBitmap is not null && _renderBitmap.Size.Width == width && _renderBitmap.Size.Height == height)
        {
            return;
        }

        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        if (surface is null)
        {
            return;
        }

        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(248, 250, 252));

        DrawGrid(canvas, width, height);

        if (_picture is not null)
        {
            canvas.Save();
            canvas.Translate((float)_panX, (float)_panY);
            canvas.Scale((float)_zoom);
            canvas.DrawPicture(_picture);
            canvas.Restore();
        }

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 95);
        using var stream = new MemoryStream(data.ToArray());

        _renderBitmap?.Dispose();
        _renderBitmap = new Bitmap(stream);
        _bitmapDirty = false;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _renderBitmap?.Dispose();
        _renderBitmap = null;
    }

    private void DrawGrid(SKCanvas canvas, int viewportWidth, int viewportHeight)
    {
        var worldLeft = (-_panX) / _zoom;
        var worldRight = (viewportWidth - _panX) / _zoom;
        var worldTop = (-_panY) / _zoom;
        var worldBottom = (viewportHeight - _panY) / _zoom;

        var spacing1 = PxPerMm;
        var spacing10 = 10 * PxPerMm;
        var spacing50 = 50 * PxPerMm;

        if ((_zoom * spacing1) >= 10)
        {
            DrawGridLevel(canvas, worldLeft, worldRight, worldTop, worldBottom, spacing1, new SKColor(240, 240, 240), 1f);
        }

        DrawGridLevel(canvas, worldLeft, worldRight, worldTop, worldBottom, spacing10, new SKColor(209, 213, 219), 1.3f);
        DrawGridLevel(canvas, worldLeft, worldRight, worldTop, worldBottom, spacing50, new SKColor(148, 163, 184), 1.8f);
    }

    private void DrawGridLevel(
        SKCanvas canvas,
        double worldLeft,
        double worldRight,
        double worldTop,
        double worldBottom,
        double spacing,
        SKColor color,
        float width)
    {
        var startX = Math.Floor(worldLeft / spacing) * spacing;
        var endX = Math.Ceiling(worldRight / spacing) * spacing;

        var startY = Math.Floor(worldTop / spacing) * spacing;
        var endY = Math.Ceiling(worldBottom / spacing) * spacing;

        using var paint = new SKPaint
        {
            Color = color,
            IsAntialias = false,
            StrokeWidth = width / (float)_zoom,
            Style = SKPaintStyle.Stroke
        };

        canvas.Save();
        canvas.Translate((float)_panX, (float)_panY);
        canvas.Scale((float)_zoom);

        for (var x = startX; x <= endX; x += spacing)
        {
            canvas.DrawLine((float)x, (float)startY, (float)x, (float)endY, paint);
        }

        for (var y = startY; y <= endY; y += spacing)
        {
            canvas.DrawLine((float)startX, (float)y, (float)endX, (float)y, paint);
        }

        canvas.Restore();
    }
}
