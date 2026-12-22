using ReverseGeocodeApi.Extensions;
using ReverseGeocodeApi.Models;
using ReverseGeocodeApi.Services;
using Serilog;
using Serilog.Formatting.Json;

try
{
    var config = new ConfigurationBuilder();
    var externalFile = Environment.GetEnvironmentVariable("LOCAL_CONFIG_FILE");
    if (!string.IsNullOrEmpty(externalFile))
    {
        if (!Path.IsPathFullyQualified(externalFile) || IsInApplication(externalFile))
            throw new InvalidOperationException();
        config.AddJsonFile(externalFile, optional: false, reloadOnChange: false);
    }
    var settings = config.AddEnvironmentVariables().Build();
    var dataRoot = Path.Combine(AppContext.BaseDirectory, "Data");
    if (args is ["--validate-dataset"])
    {
        var verified = new CaopDatasetService(CaopOptions.FromConfiguration(settings), dataRoot);
        Console.WriteLine("Validated {0} entries for {1}.", verified.Parishes.Count, verified.Dataset);
        return 0;
    }

    var logs = settings["Local:LogDirectory"];
    if (string.IsNullOrWhiteSpace(logs) || !Path.IsPathFullyQualified(logs) || IsInApplication(logs))
        throw new InvalidOperationException();
    Directory.CreateDirectory(logs);
    Log.Logger = new LoggerConfiguration()
        .WriteTo.File(new JsonFormatter(), Path.Combine(logs, "api-.log"),
            rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14,
            fileSizeLimitBytes: 16 * 1024 * 1024, rollOnFileSizeLimit: true, shared: true)
        .CreateLogger();

    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        ContentRootPath = AppContext.BaseDirectory,
        EnvironmentName = Environments.Production
    });
    await using var app = LocalApplication.Build(builder, settings, dataRoot);
    Log.Information("Local API starting");
    await app.RunAsync();
    return 0;
}
catch (Exception ex)
{
    Log.Error("Startup or validation failed ({FailureKind})", ex.GetType().Name);
    Console.Error.WriteLine("Local startup or validation failed. Check configuration, permissions and dataset.");
    return 1;
}
finally
{
    Log.CloseAndFlush();
}

static bool IsInApplication(string path)
{
    var relative = Path.GetRelativePath(AppContext.BaseDirectory, Path.GetFullPath(path));
    return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar);
}
