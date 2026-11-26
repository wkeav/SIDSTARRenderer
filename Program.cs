using Avalonia;
using SIDSTARRenderer.Tests;

if (args.Length > 0 && args[0] == "--test")
{
    var cifpPath = args.Length > 1
        ? args[1]
        : Path.Combine(AppContext.BaseDirectory, "Data", "FAACIFP18");

    if (!File.Exists(cifpPath))
    {
        Console.Error.WriteLine($"CIFP file not found: {cifpPath}");
        Console.Error.WriteLine("Pass the path to FAACIFP18 as the second argument.");
        return 1;
    }

    ParserSmokeTest.RunAll(cifpPath);
    return 0;
}

return BuildAvaloniaApp()
    .StartWithClassicDesktopLifetime(args);

static AppBuilder BuildAvaloniaApp() =>
    AppBuilder.Configure<SIDSTARRenderer.App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();
