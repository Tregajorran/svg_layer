namespace SvgLayering.Core;

public sealed class SvgLayeringResult
{
    public required string SvgContent { get; init; }

    public required double CanvasWidthPx { get; init; }

    public required double CanvasHeightPx { get; init; }

    public required int LayerCount { get; init; }
}
