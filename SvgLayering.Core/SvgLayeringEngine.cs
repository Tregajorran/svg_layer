using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Clipper2Lib;
using SkiaSharp;

namespace SvgLayering.Core;

public sealed class SvgLayeringEngine
{
    private const double PxPerMm = 96.0 / 25.4;

    private static readonly HashSet<string> DrawableElementNames =
    [
        "path", "rect", "circle", "ellipse", "polygon", "polyline", "line"
    ];

    private static readonly HashSet<string> IgnoredAncestorNames =
    [
        "defs", "clipPath", "mask", "pattern", "symbol", "marker"
    ];

    private static readonly HashSet<string> GeometryAttributeNames =
    [
        "d", "x", "y", "width", "height", "rx", "ry", "cx", "cy", "r", "x1", "y1", "x2", "y2", "points"
    ];

    public SvgLayeringResult Generate(string svgContent, LayeringOptions options)
    {
        if (string.IsNullOrWhiteSpace(svgContent))
        {
            throw new ArgumentException("SVG content cannot be empty.", nameof(svgContent));
        }

        if (options.ExtraLayers < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options.ExtraLayers), "ExtraLayers must be >= 0.");
        }

        if (options.OffsetPerLayerMm < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options.OffsetPerLayerMm), "OffsetPerLayerMm must be >= 0.");
        }

        var doc = XDocument.Parse(svgContent, LoadOptions.PreserveWhitespace);
        var root = doc.Root ?? throw new InvalidOperationException("SVG root element is missing.");
        if (!string.Equals(root.Name.LocalName, "svg", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Input is not a valid SVG document.");
        }

        var (widthPx, heightPx) = ResolveCanvasSize(root);
        if (widthPx <= 0 || heightPx <= 0)
        {
            throw new InvalidOperationException("SVG width/height could not be determined.");
        }

        var drawables = root
            .Descendants()
            .Where(x => DrawableElementNames.Contains(x.Name.LocalName))
            .Where(x => !x.Ancestors().Any(a => IgnoredAncestorNames.Contains(a.Name.LocalName)))
            .ToList();

        if (drawables.Count == 0)
        {
            return new SvgLayeringResult
            {
                SvgContent = doc.ToString(SaveOptions.DisableFormatting),
                CanvasWidthPx = widthPx,
                CanvasHeightPx = heightPx,
                LayerCount = 0
            };
        }

        var originals = drawables.Select(x => new XElement(x)).ToList();
        var preparedElements = originals.Select(PrepareElement).ToList();

        foreach (var drawable in drawables)
        {
            drawable.Remove();
        }

        var wrapperGroup = new XElement(root.Name.Namespace + "g",
            new XAttribute("id", "generated-layers"));

        var nextLayerIndex = 0;
        if (options.IncludeOriginal)
        {
            var originalLayer = CreateLayerGroup(root.Name.Namespace, nextLayerIndex, originals);
            wrapperGroup.Add(originalLayer);
            nextLayerIndex++;
        }

        for (var i = 1; i <= options.ExtraLayers; i++)
        {
            var offsetPx = i * options.OffsetPerLayerMm * PxPerMm;
            if (options.Direction == LayerDirection.Inward)
            {
                offsetPx *= -1;
            }

            var effectiveMergeThresholdMultiplier = options.MergeProximityMultiplier;
            if (options.ClosedShapeInnerPathMode == InnerPathMode.KeepHoles
                && options.AutoClampMergeThresholdWhenKeepingHoles)
            {
                effectiveMergeThresholdMultiplier = Math.Min(
                    effectiveMergeThresholdMultiplier,
                    Math.Max(0, options.SafeKeepHolesMergeThresholdMultiplier));
            }

            var transformedGeometries = new List<GeneratedElement>(originals.Count);
            foreach (var prepared in preparedElements)
            {
                var generated = GenerateOffsetElements(root.Name.Namespace, prepared, offsetPx, i);
                transformedGeometries.AddRange(generated);
            }

            var transformed = options.MergeOverlappingClosedOffsetsPerLayer
                ? ApplyPerLayerGlobalUnion(
                    root.Name.Namespace,
                    transformedGeometries,
                    i,
                    Math.Abs(offsetPx),
                    effectiveMergeThresholdMultiplier,
                    options.ClosedShapeInnerPathMode)
                : transformedGeometries.Select(x => x.Element).ToList();

            var layer = CreateLayerGroup(root.Name.Namespace, nextLayerIndex, transformed);
            wrapperGroup.Add(layer);
            nextLayerIndex++;
        }

        root.Add(wrapperGroup);

        return new SvgLayeringResult
        {
            SvgContent = doc.ToString(SaveOptions.DisableFormatting),
            CanvasWidthPx = widthPx,
            CanvasHeightPx = heightPx,
            LayerCount = nextLayerIndex
        };
    }

    private static List<GeneratedElement> GenerateOffsetElements(XNamespace ns, PreparedElement prepared, double deltaPx, int layerIndex)
    {
        if (!prepared.CanOffset || prepared.BasePaths.Count == 0)
        {
            return [new GeneratedElement(new XElement(prepared.Source), false)];
        }

        PathsD sourcePaths = prepared.BasePaths;
        if (prepared.EndType == EndType.Polygon)
        {
            // Union first to clean self-intersections before inflating.
            sourcePaths = Clipper.Union(sourcePaths, FillRule.NonZero);
        }

        var offsetPaths = Clipper.InflatePaths(
            sourcePaths,
            deltaPx,
            JoinType.Round,
            prepared.EndType,
            2.0,
            6,
            0.0);

        var result = new List<GeneratedElement>(offsetPaths.Count);
        var pathIndex = 0;
        foreach (var path in offsetPaths)
        {
            if (path.Count < 2)
            {
                continue;
            }

            var close = prepared.EndType == EndType.Polygon || IsClosedPath(path);
            var d = ToSvgPathData(path, close);
            if (string.IsNullOrWhiteSpace(d))
            {
                continue;
            }

            var output = new XElement(ns + "path");
            CopyPresentationAttributes(prepared.Source, output);
            output.SetAttributeValue("d", d);

            var sourceId = (string?)prepared.Source.Attribute("id");
            if (!string.IsNullOrWhiteSpace(sourceId))
            {
                output.SetAttributeValue("id", $"{sourceId}-l{layerIndex}-p{pathIndex}");
            }

            result.Add(new GeneratedElement(output, close));
            pathIndex++;
        }

        return result;
    }

    private static List<XElement> ApplyPerLayerGlobalUnion(
        XNamespace ns,
        List<GeneratedElement> layerElements,
        int layerIndex,
        double baseOffsetPx,
        double mergeProximityMultiplier,
        InnerPathMode innerPathMode)
    {
        var openOrUnmerged = layerElements.Where(x => !x.IsClosed).Select(x => x.Element).ToList();
        var closed = layerElements.Where(x => x.IsClosed).Select(x => x.Element).ToList();

        if (closed.Count == 0)
        {
            return openOrUnmerged;
        }

        var closedPaths = new PathsD();
        foreach (var element in closed)
        {
            if (!TryBuildSkPath(element, out var path, out _) || path is null)
            {
                continue;
            }

            using (path)
            {
                var contours = FlattenPath(path);
                foreach (var contour in contours)
                {
                    if (IsClosedPath(contour))
                    {
                        closedPaths.Add(contour);
                    }
                }
            }
        }

        if (closedPaths.Count == 0)
        {
            openOrUnmerged.AddRange(closed);
            return openOrUnmerged;
        }

        var proximityPx = Math.Max(0, baseOffsetPx * mergeProximityMultiplier);
        PathsD merged;

        if (proximityPx > 0.0001)
        {
            var expanded = Clipper.InflatePaths(
                closedPaths,
                proximityPx,
                JoinType.Round,
                EndType.Polygon,
                2.0,
                6,
                0.0);

            var expandedUnion = Clipper.Union(expanded, FillRule.NonZero);

            var shrunken = Clipper.InflatePaths(
                expandedUnion,
                -proximityPx,
                JoinType.Round,
                EndType.Polygon,
                2.0,
                6,
                0.0);

            merged = Clipper.Union(shrunken, FillRule.NonZero);
        }
        else
        {
            merged = Clipper.Union(closedPaths, FillRule.NonZero);
        }

        if (merged.Count == 0)
        {
            openOrUnmerged.AddRange(closed);
            return openOrUnmerged;
        }

        if (innerPathMode == InnerPathMode.RemoveInnerPaths)
        {
            merged = KeepOnlyOuterContours(merged);
            if (merged.Count == 0)
            {
                return openOrUnmerged;
            }
        }

        var mergedElements = new List<XElement>(merged.Count + openOrUnmerged.Count);
        var styleSource = closed[0];

        var mergedIndex = 0;
        foreach (var path in merged)
        {
            if (path.Count < 3)
            {
                continue;
            }

            var output = new XElement(ns + "path");
            CopyPresentationAttributes(styleSource, output);
            output.SetAttributeValue("d", ToSvgPathData(path, true));
            output.SetAttributeValue("id", $"layer-{layerIndex}-merged-{mergedIndex}");
            mergedElements.Add(output);
            mergedIndex++;
        }

        mergedElements.AddRange(openOrUnmerged);
        return mergedElements;
    }

    private static PathsD KeepOnlyOuterContours(PathsD paths)
    {
        if (paths.Count == 0)
        {
            return paths;
        }

        // Clipper returns opposite winding for holes; detect the dominant outer winding in this layer.
        var dominantSign = Math.Sign(paths
            .OrderByDescending(p => Math.Abs(Clipper.Area(p)))
            .Select(Clipper.Area)
            .FirstOrDefault());

        if (dominantSign == 0)
        {
            return paths;
        }

        var filtered = new PathsD(paths.Count);
        foreach (var path in paths)
        {
            var sign = Math.Sign(Clipper.Area(path));
            if (sign == dominantSign)
            {
                filtered.Add(path);
            }
        }

        return filtered;
    }

    private static PreparedElement PrepareElement(XElement element)
    {
        if (!TryBuildSkPath(element, out var path, out var endType) || path is null)
        {
            return new PreparedElement(element, false, EndType.Polygon, new PathsD());
        }

        using (path)
        {
            var flattened = FlattenPath(path);
            return new PreparedElement(element, flattened.Count > 0, endType, flattened);
        }
    }

    private static bool TryBuildSkPath(XElement element, out SKPath? path, out EndType endType)
    {
        path = null;
        endType = EndType.Polygon;

        var name = element.Name.LocalName;

        if (string.Equals(name, "path", StringComparison.OrdinalIgnoreCase))
        {
            var d = (string?)element.Attribute("d");
            if (string.IsNullOrWhiteSpace(d))
            {
                return false;
            }

            path = SKPath.ParseSvgPathData(d);
            endType = EndType.Polygon;
            return path is not null;
        }

        if (string.Equals(name, "rect", StringComparison.OrdinalIgnoreCase))
        {
            var x = ParseLengthToPx((string?)element.Attribute("x"));
            var y = ParseLengthToPx((string?)element.Attribute("y"));
            var w = ParseLengthToPx((string?)element.Attribute("width"));
            var h = ParseLengthToPx((string?)element.Attribute("height"));
            if (w <= 0 || h <= 0)
            {
                return false;
            }

            var rx = ParseLengthToPx((string?)element.Attribute("rx"));
            var ry = ParseLengthToPx((string?)element.Attribute("ry"));

            var p = new SKPath();
            if (rx > 0 || ry > 0)
            {
                p.AddRoundRect(new SKRect((float)x, (float)y, (float)(x + w), (float)(y + h)), (float)rx, (float)ry);
            }
            else
            {
                p.AddRect(new SKRect((float)x, (float)y, (float)(x + w), (float)(y + h)));
            }

            path = p;
            endType = EndType.Polygon;
            return true;
        }

        if (string.Equals(name, "circle", StringComparison.OrdinalIgnoreCase))
        {
            var cx = ParseLengthToPx((string?)element.Attribute("cx"));
            var cy = ParseLengthToPx((string?)element.Attribute("cy"));
            var r = ParseLengthToPx((string?)element.Attribute("r"));
            if (r <= 0)
            {
                return false;
            }

            var p = new SKPath();
            p.AddCircle((float)cx, (float)cy, (float)r);
            path = p;
            endType = EndType.Polygon;
            return true;
        }

        if (string.Equals(name, "ellipse", StringComparison.OrdinalIgnoreCase))
        {
            var cx = ParseLengthToPx((string?)element.Attribute("cx"));
            var cy = ParseLengthToPx((string?)element.Attribute("cy"));
            var rx = ParseLengthToPx((string?)element.Attribute("rx"));
            var ry = ParseLengthToPx((string?)element.Attribute("ry"));
            if (rx <= 0 || ry <= 0)
            {
                return false;
            }

            var p = new SKPath();
            p.AddOval(new SKRect((float)(cx - rx), (float)(cy - ry), (float)(cx + rx), (float)(cy + ry)));
            path = p;
            endType = EndType.Polygon;
            return true;
        }

        if (string.Equals(name, "line", StringComparison.OrdinalIgnoreCase))
        {
            var x1 = ParseLengthToPx((string?)element.Attribute("x1"));
            var y1 = ParseLengthToPx((string?)element.Attribute("y1"));
            var x2 = ParseLengthToPx((string?)element.Attribute("x2"));
            var y2 = ParseLengthToPx((string?)element.Attribute("y2"));

            if (Math.Abs(x1 - x2) < 1e-9 && Math.Abs(y1 - y2) < 1e-9)
            {
                return false;
            }

            var p = new SKPath();
            p.MoveTo((float)x1, (float)y1);
            p.LineTo((float)x2, (float)y2);
            path = p;
            endType = EndType.Joined;
            return true;
        }

        if (string.Equals(name, "polygon", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "polyline", StringComparison.OrdinalIgnoreCase))
        {
            var points = ParsePoints((string?)element.Attribute("points"));
            if (points.Count < 2)
            {
                return false;
            }

            var skPoints = points.Select(p => new SKPoint((float)p.X, (float)p.Y)).ToArray();
            var p = new SKPath();
            var isClosed = string.Equals(name, "polygon", StringComparison.OrdinalIgnoreCase);
            p.AddPoly(skPoints, isClosed);
            path = p;
            endType = isClosed ? EndType.Polygon : EndType.Joined;
            return true;
        }

        return false;
    }

    private static PathsD FlattenPath(SKPath path)
    {
        var contours = new PathsD();
        using var measure = new SKPathMeasure(path, false, 1f);

        do
        {
            var length = measure.Length;
            if (length <= 0)
            {
                continue;
            }

            var sampleStepPx = Math.Max(0.75, PxPerMm * 0.35);
            var sampleCount = Math.Max(12, (int)Math.Ceiling(length / (float)sampleStepPx));
            var contour = new PathD(sampleCount + 1);

            for (var i = 0; i <= sampleCount; i++)
            {
                var distance = length * i / sampleCount;
                if (!measure.GetPosition(distance, out var position))
                {
                    continue;
                }

                AddUniquePoint(contour, new PointD(position.X, position.Y));
            }

            if (contour.Count < 2)
            {
                continue;
            }

            if (measure.IsClosed && !PointsNear(contour[0], contour[^1]))
            {
                contour.Add(contour[0]);
            }

            contours.Add(contour);
        }
        while (measure.NextContour());

        return contours;
    }

    private static void AddUniquePoint(PathD contour, PointD point)
    {
        if (contour.Count == 0 || !PointsNear(contour[^1], point))
        {
            contour.Add(point);
        }
    }

    private static bool PointsNear(PointD a, PointD b)
    {
        const double eps = 1e-6;
        return Math.Abs(a.x - b.x) <= eps && Math.Abs(a.y - b.y) <= eps;
    }

    private static bool IsClosedPath(PathD path)
    {
        if (path.Count < 3)
        {
            return false;
        }

        return PointsNear(path[0], path[^1]);
    }

    private static string ToSvgPathData(PathD path, bool close)
    {
        if (path.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(path.Count * 16);
        sb.Append("M ");
        sb.Append(path[0].x.ToString("0.######", CultureInfo.InvariantCulture));
        sb.Append(' ');
        sb.Append(path[0].y.ToString("0.######", CultureInfo.InvariantCulture));

        for (var i = 1; i < path.Count; i++)
        {
            sb.Append(" L ");
            sb.Append(path[i].x.ToString("0.######", CultureInfo.InvariantCulture));
            sb.Append(' ');
            sb.Append(path[i].y.ToString("0.######", CultureInfo.InvariantCulture));
        }

        if (close && !IsClosedPath(path))
        {
            sb.Append(" Z");
        }

        return sb.ToString();
    }

    private static void CopyPresentationAttributes(XElement source, XElement destination)
    {
        foreach (var attr in source.Attributes())
        {
            if (GeometryAttributeNames.Contains(attr.Name.LocalName) || string.Equals(attr.Name.LocalName, "id", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            destination.SetAttributeValue(attr.Name, attr.Value);
        }
    }

    private static XElement CreateLayerGroup(XNamespace ns, int index, List<XElement> elements)
    {
        var group = new XElement(ns + "g",
            new XAttribute("id", $"layer-{index}"),
            new XAttribute("data-layer-index", index.ToString(CultureInfo.InvariantCulture)));

        foreach (var element in elements)
        {
            group.Add(element);
        }

        return group;
    }

    private static List<(double X, double Y)> ParsePoints(string? raw)
    {
        var result = new List<(double X, double Y)>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return result;
        }

        var tokens = raw
            .Replace(',', ' ')
            .Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

        for (var i = 0; i + 1 < tokens.Length; i += 2)
        {
            if (double.TryParse(tokens[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                && double.TryParse(tokens[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
            {
                result.Add((x, y));
            }
        }

        return result;
    }

    private static (double WidthPx, double HeightPx) ResolveCanvasSize(XElement root)
    {
        var viewBox = (string?)root.Attribute("viewBox");
        if (!string.IsNullOrWhiteSpace(viewBox))
        {
            var parts = viewBox
                .Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : double.NaN)
                .ToArray();

            if (parts.Length == 4 && !parts.Any(double.IsNaN) && parts[2] > 0 && parts[3] > 0)
            {
                return (parts[2], parts[3]);
            }
        }

        var widthText = (string?)root.Attribute("width");
        var heightText = (string?)root.Attribute("height");

        var widthPx = ParseLengthToPx(widthText);
        var heightPx = ParseLengthToPx(heightText);

        return (widthPx, heightPx);
    }

    private static double ParseLengthToPx(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 0;
        }

        var value = raw.Trim();

        var units = new[] { "mm", "cm", "in", "pt", "pc", "px" };
        foreach (var unit in units)
        {
            if (value.EndsWith(unit, StringComparison.OrdinalIgnoreCase))
            {
                var numeric = value[..^unit.Length].Trim();
                if (!double.TryParse(numeric, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount))
                {
                    return 0;
                }

                return unit.ToLowerInvariant() switch
                {
                    "mm" => amount * PxPerMm,
                    "cm" => amount * (10 * PxPerMm),
                    "in" => amount * 96.0,
                    "pt" => amount * (96.0 / 72.0),
                    "pc" => amount * 16.0,
                    "px" => amount,
                    _ => amount
                };
            }
        }

        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var rawValue)
            ? rawValue
            : 0;
    }

    private sealed record PreparedElement(XElement Source, bool CanOffset, EndType EndType, PathsD BasePaths);

    private sealed record GeneratedElement(XElement Element, bool IsClosed);
}
