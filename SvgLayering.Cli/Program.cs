using SvgLayering.Core;

if (args.Any(a => a is "--help" or "-h"))
{
	PrintHelp();
	return;
}

if (args.Length == 0)
{
	await RunInteractiveAsync();
	return;
}

if (args.Length < 2)
{
	Console.Error.WriteLine("Error: input and output files are required.");
	PrintHelp();
	return;
}

await RunWithArgsAsync(args);

static async Task RunWithArgsAsync(string[] args)
{
	var inputPath = args[0];
	var outputPath = args[1];

	if (!File.Exists(inputPath))
	{
		Console.Error.WriteLine($"Error: input file not found: {inputPath}");
		return;
	}

	var extra = ReadIntArg(args, "--extra", 3);
	var offsetMm = ReadDoubleArg(args, "--offset", 0.5);
	var direction = ReadDirectionArg(args, "--direction", LayerDirection.Outward);
	var mergeThresholdMultiplier = ReadDoubleArg(args, "--merge-threshold-mult", 1.5);
    var innerPathMode = ReadInnerPathModeArg(args, "--inner-paths", InnerPathMode.KeepHoles);
    var autoSafeKeepHoles = ReadBoolArg(args, "--auto-safe-keep-holes", true);
    var safeKeepHolesCap = ReadDoubleArg(args, "--safe-keep-holes-cap", 0.5);

	await GenerateAsync(
		inputPath,
		outputPath,
		extra,
		offsetMm,
		direction,
		mergeThresholdMultiplier,
		innerPathMode,
		autoSafeKeepHoles,
		safeKeepHolesCap);
}

static async Task RunInteractiveAsync()
{
	Console.WriteLine("SVG Multilayer CLI (interactive mode)");
	Console.WriteLine("Press Enter to use defaults shown in [brackets].");
	Console.WriteLine();

	Console.Write("Input SVG path: ");
	var inputPath = (Console.ReadLine() ?? string.Empty).Trim().Trim('"');
	if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
	{
		Console.Error.WriteLine("Input file not found.");
		PauseBeforeExit();
		return;
	}

	var defaultOutput = Path.Combine(
		Path.GetDirectoryName(inputPath) ?? Environment.CurrentDirectory,
		$"{Path.GetFileNameWithoutExtension(inputPath)}.layered.svg");

	Console.Write($"Output SVG path [{defaultOutput}]: ");
	var outputPathInput = (Console.ReadLine() ?? string.Empty).Trim().Trim('"');
	var outputPath = string.IsNullOrWhiteSpace(outputPathInput) ? defaultOutput : outputPathInput;

	Console.Write("Extra layers [3]: ");
	var extra = ParseIntOrDefault(Console.ReadLine(), 3);

	Console.Write("Offset per layer mm [0.5]: ");
	var offset = ParseDoubleOrDefault(Console.ReadLine(), 0.5);

	Console.Write("Direction outward|inward [outward]: ");
	var directionText = (Console.ReadLine() ?? string.Empty).Trim();
	var direction = string.Equals(directionText, "inward", StringComparison.OrdinalIgnoreCase)
		? LayerDirection.Inward
		: LayerDirection.Outward;

	Console.Write("Merge threshold multiplier [1.5]: ");
	var mergeThresholdMultiplier = ParseDoubleOrDefault(Console.ReadLine(), 1.5);

	Console.Write("Inner paths keep|remove [keep]: ");
	var innerPathText = (Console.ReadLine() ?? string.Empty).Trim();
	var innerPathMode = string.Equals(innerPathText, "remove", StringComparison.OrdinalIgnoreCase)
		? InnerPathMode.RemoveInnerPaths
		: InnerPathMode.KeepHoles;

	Console.Write("Auto-safe merge cap when keeping holes true|false [true]: ");
	var autoSafeKeepHoles = ParseBoolOrDefault(Console.ReadLine(), true);

	Console.Write("Safe keep-holes merge cap [0.5]: ");
	var safeKeepHolesCap = ParseDoubleOrDefault(Console.ReadLine(), 0.5);

	await GenerateAsync(
		inputPath,
		outputPath,
		extra,
		offset,
		direction,
		mergeThresholdMultiplier,
		innerPathMode,
		autoSafeKeepHoles,
		safeKeepHolesCap);
	PauseBeforeExit();
}

static async Task GenerateAsync(
	string inputPath,
	string outputPath,
	int extraLayers,
	double offsetMm,
	LayerDirection direction,
	double mergeThresholdMultiplier,
	InnerPathMode innerPathMode,
	bool autoSafeKeepHoles,
	double safeKeepHolesCap)
{
	var options = new LayeringOptions
	{
		ExtraLayers = Math.Max(0, extraLayers),
		OffsetPerLayerMm = Math.Max(0, offsetMm),
		Direction = direction,
		IncludeOriginal = true,
		MergeOverlappingClosedOffsetsPerLayer = true,
		MergeProximityMultiplier = Math.Max(0, mergeThresholdMultiplier),
		ClosedShapeInnerPathMode = innerPathMode,
		AutoClampMergeThresholdWhenKeepingHoles = autoSafeKeepHoles,
		SafeKeepHolesMergeThresholdMultiplier = Math.Max(0, safeKeepHolesCap)
	};

	try
	{
		var inputSvg = await File.ReadAllTextAsync(inputPath);
		var engine = new SvgLayeringEngine();
		var result = engine.Generate(inputSvg, options);

		await File.WriteAllTextAsync(outputPath, result.SvgContent);
		Console.WriteLine($"Generated {result.LayerCount} layers to '{outputPath}'.");
	}
	catch (Exception ex)
	{
		Console.Error.WriteLine($"Generation failed: {ex.Message}");
	}
}

static int ParseIntOrDefault(string? value, int fallback)
{
	return int.TryParse(value, out var parsed) ? parsed : fallback;
}

static double ParseDoubleOrDefault(string? value, double fallback)
{
	return double.TryParse(
		value,
		System.Globalization.NumberStyles.Float,
		System.Globalization.CultureInfo.InvariantCulture,
		out var parsed)
		? parsed
		: fallback;
}

static bool ParseBoolOrDefault(string? value, bool fallback)
{
	if (string.IsNullOrWhiteSpace(value))
	{
		return fallback;
	}

	if (bool.TryParse(value, out var b))
	{
		return b;
	}

	if (string.Equals(value, "1", StringComparison.OrdinalIgnoreCase)
		|| string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase)
		|| string.Equals(value, "y", StringComparison.OrdinalIgnoreCase))
	{
		return true;
	}

	if (string.Equals(value, "0", StringComparison.OrdinalIgnoreCase)
		|| string.Equals(value, "no", StringComparison.OrdinalIgnoreCase)
		|| string.Equals(value, "n", StringComparison.OrdinalIgnoreCase))
	{
		return false;
	}

	return fallback;
}

static void PauseBeforeExit()
{
	Console.WriteLine();
	Console.Write("Press Enter to exit...");
	Console.ReadLine();
}

static int ReadIntArg(string[] args, string name, int fallback)
{
	var value = ReadArg(args, name);
	return int.TryParse(value, out var parsed) ? parsed : fallback;
}

static double ReadDoubleArg(string[] args, string name, double fallback)
{
	var value = ReadArg(args, name);
	return double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
		? parsed
		: fallback;
}

static LayerDirection ReadDirectionArg(string[] args, string name, LayerDirection fallback)
{
	var value = ReadArg(args, name);
	return string.Equals(value, "inward", StringComparison.OrdinalIgnoreCase)
		? LayerDirection.Inward
		: string.Equals(value, "outward", StringComparison.OrdinalIgnoreCase)
			? LayerDirection.Outward
			: fallback;
}

static InnerPathMode ReadInnerPathModeArg(string[] args, string name, InnerPathMode fallback)
{
	var value = ReadArg(args, name);
	return string.Equals(value, "remove", StringComparison.OrdinalIgnoreCase)
		? InnerPathMode.RemoveInnerPaths
		: string.Equals(value, "keep", StringComparison.OrdinalIgnoreCase)
			? InnerPathMode.KeepHoles
			: fallback;
}

static string? ReadArg(string[] args, string name)
{
	for (var i = 0; i < args.Length - 1; i++)
	{
		if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
		{
			return args[i + 1];
		}
	}

	return null;
}

static bool ReadBoolArg(string[] args, string name, bool fallback)
{
	return ParseBoolOrDefault(ReadArg(args, name), fallback);
}

static void PrintHelp()
{
	Console.WriteLine("SVG Multilayer CLI");
	Console.WriteLine("Usage:");
	Console.WriteLine("  SvgLayering.Cli <input.svg> <output.svg> [--extra N] [--offset MM] [--direction outward|inward] [--merge-threshold-mult K] [--inner-paths keep|remove] [--auto-safe-keep-holes true|false] [--safe-keep-holes-cap K]");
}
