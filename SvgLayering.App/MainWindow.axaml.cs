using System.Globalization;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SvgLayering.Core;

namespace SvgLayering.App;

public partial class MainWindow : Window
{
    private static readonly string[] LayerPalette =
    [
        "#E11D48", "#2563EB", "#16A34A", "#EA580C", "#7C3AED", "#0891B2", "#B91C1C", "#0F766E", "#A16207", "#4F46E5"
    ];

    private static readonly HashSet<string> DrawableElementNames =
    [
        "path", "rect", "circle", "ellipse", "polygon", "polyline", "line"
    ];

    private readonly SvgLayeringEngine _engine = new();
    private string? _sourceSvg;
    private string? _generatedSvg;

    public MainWindow()
    {
        InitializeComponent();
    }

    private async void OnLoadSvgClicked(object? sender, RoutedEventArgs e)
    {
        if (StorageProvider is null)
        {
            SetStatus("Storage provider is unavailable in this environment.");
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("SVG files")
                {
                    Patterns = ["*.svg"]
                }
            ]
        });

        var file = files.FirstOrDefault();
        if (file is null)
        {
            return;
        }

        await using var stream = await file.OpenReadAsync();
        using var reader = new StreamReader(stream);
        _sourceSvg = await reader.ReadToEndAsync();

        GenerateAndShow();
    }

    private void OnGenerateClicked(object? sender, RoutedEventArgs e)
    {
        GenerateAndShow();
    }

    private async void OnExportClicked(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_generatedSvg))
        {
            SetStatus("Generate a layered SVG before exporting.");
            return;
        }

        if (StorageProvider is null)
        {
            SetStatus("Storage provider is unavailable in this environment.");
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = "layered.svg",
            FileTypeChoices =
            [
                new FilePickerFileType("SVG files")
                {
                    Patterns = ["*.svg"]
                }
            ]
        });

        if (file is null)
        {
            return;
        }

        await using var writeStream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(writeStream);
        await writer.WriteAsync(_generatedSvg);
        await writer.FlushAsync();

        SetStatus("Export complete.");
    }

    private void OnZoomFitClicked(object? sender, RoutedEventArgs e)
    {
        PreviewCanvas.ZoomToFit();
    }

    private void OnRecenterClicked(object? sender, RoutedEventArgs e)
    {
        PreviewCanvas.Recenter();
    }

    private void GenerateAndShow()
    {
        if (string.IsNullOrWhiteSpace(_sourceSvg))
        {
            SetStatus("Load an SVG first.");
            return;
        }

        if (!int.TryParse(ExtraLayersBox.Text, out var extraLayers) || extraLayers < 0)
        {
            SetStatus("Extra Layers must be a whole number >= 0.");
            return;
        }

        if (!double.TryParse(OffsetPerLayerBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var offsetMm) || offsetMm < 0)
        {
            SetStatus("Offset Per Layer must be a number >= 0.");
            return;
        }

        if (!double.TryParse(MergeThresholdBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var mergeThreshold) || mergeThreshold < 0)
        {
            SetStatus("Merge Threshold must be a number >= 0.");
            return;
        }

        if (!double.TryParse(SafeKeepHolesCapBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var safeCap) || safeCap < 0)
        {
            SetStatus("Safe cap must be a number >= 0.");
            return;
        }

        var direction = DirectionBox.SelectedIndex == 1
            ? LayerDirection.Inward
            : LayerDirection.Outward;

        var innerPathMode = InnerPathModeBox.SelectedIndex == 1
            ? InnerPathMode.RemoveInnerPaths
            : InnerPathMode.KeepHoles;

        try
        {
            var result = _engine.Generate(_sourceSvg, new LayeringOptions
            {
                ExtraLayers = extraLayers,
                OffsetPerLayerMm = offsetMm,
                Direction = direction,
                IncludeOriginal = true,
                MergeProximityMultiplier = mergeThreshold,
                ClosedShapeInnerPathMode = innerPathMode,
                AutoClampMergeThresholdWhenKeepingHoles = AutoSafeKeepHolesBox.IsChecked ?? true,
                SafeKeepHolesMergeThresholdMultiplier = safeCap
            });

            _generatedSvg = ApplyLayerDisplayOptions(
                result.SvgContent,
                ColorizeLayersBox.IsChecked ?? true,
                FilledLayersBox.IsChecked ?? false,
                ReverseLayerOrderBox.IsChecked ?? false);

            PreviewCanvas.SetSvg(_generatedSvg, result.CanvasWidthPx, result.CanvasHeightPx);

            SetStatus($"Rendered {result.LayerCount} total layer groups (including original). Drag to pan, mouse wheel to zoom.");
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to generate layers: {ex.Message}");
        }
    }

    private void SetStatus(string message)
    {
        StatusText.Text = message;
    }

    private static string ApplyLayerDisplayOptions(string svgContent, bool colorizeLayers, bool filledLayers, bool reverseLayerOrder)
    {
        if (!colorizeLayers && !reverseLayerOrder)
        {
            return svgContent;
        }

        var doc = XDocument.Parse(svgContent, LoadOptions.PreserveWhitespace);
        var root = doc.Root;
        if (root is null)
        {
            return svgContent;
        }

        var wrapper = root
            .Descendants()
            .FirstOrDefault(x => string.Equals(x.Name.LocalName, "g", StringComparison.OrdinalIgnoreCase)
                                 && string.Equals((string?)x.Attribute("id"), "generated-layers", StringComparison.OrdinalIgnoreCase));

        if (wrapper is null)
        {
            return svgContent;
        }

        var layerGroups = wrapper.Elements().Where(x => string.Equals(x.Name.LocalName, "g", StringComparison.OrdinalIgnoreCase)).ToList();
        if (layerGroups.Count == 0)
        {
            return svgContent;
        }

        if (reverseLayerOrder)
        {
            foreach (var group in layerGroups)
            {
                group.Remove();
            }

            for (var i = layerGroups.Count - 1; i >= 0; i--)
            {
                wrapper.Add(layerGroups[i]);
            }

            layerGroups = wrapper.Elements().Where(x => string.Equals(x.Name.LocalName, "g", StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (colorizeLayers)
        {
            for (var i = 0; i < layerGroups.Count; i++)
            {
                var color = LayerPalette[i % LayerPalette.Length];
                foreach (var drawable in layerGroups[i].DescendantsAndSelf().Where(x => DrawableElementNames.Contains(x.Name.LocalName)))
                {
                    drawable.SetAttributeValue("stroke", color);
                    drawable.SetAttributeValue("stroke-width", "0.75");

                    if (filledLayers)
                    {
                        drawable.SetAttributeValue("fill", color);
                        drawable.SetAttributeValue("fill-opacity", "0.22");
                    }
                    else
                    {
                        drawable.SetAttributeValue("fill", "none");
                        drawable.Attribute("fill-opacity")?.Remove();
                    }
                }
            }
        }

        return doc.ToString(SaveOptions.DisableFormatting);
    }
}