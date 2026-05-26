namespace SvgLayering.Core;

public enum LayerDirection
{
    Outward,
    Inward
}

public enum InnerPathMode
{
    KeepHoles,
    RemoveInnerPaths
}

public sealed class LayeringOptions
{
    public int ExtraLayers { get; init; } = 3;

    public double OffsetPerLayerMm { get; init; } = 0.5;

    public LayerDirection Direction { get; init; } = LayerDirection.Outward;

    public bool IncludeOriginal { get; init; } = true;

    public bool MergeOverlappingClosedOffsetsPerLayer { get; init; } = true;

    public double MergeProximityMultiplier { get; init; } = 1.5;

    public InnerPathMode ClosedShapeInnerPathMode { get; init; } = InnerPathMode.KeepHoles;

    public bool AutoClampMergeThresholdWhenKeepingHoles { get; init; } = true;

    public double SafeKeepHolesMergeThresholdMultiplier { get; init; } = 0.5;
}
