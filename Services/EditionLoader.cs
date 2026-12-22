using ReverseGeocodeApi.Models;
using Serilog;

namespace ReverseGeocodeApi.Services;

public sealed record EditionState(string Status, CaopDatasetService? Active);

public sealed class EditionLoader(CaopOptions options, string dataRoot) : BackgroundService
{
    private volatile EditionState _state = new("loading", null);
    public EditionState State => _state;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var validated = new CaopDatasetService(options, dataRoot, stoppingToken);
            stoppingToken.ThrowIfCancellationRequested();
            _state = new("ready", validated);
            Log.Information("Dataset ready with {RecordCount} parishes", validated.Parishes.Count);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _state = new("failed", null);
            Log.Error("Dataset validation failed ({FailureKind})", ex.GetType().Name);
        }
        return Task.CompletedTask;
    }
}
