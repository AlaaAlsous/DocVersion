namespace DocVersion.Server.Services;

public class BinCleanupService : IHostedService, IDisposable
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<BinCleanupService> _logger;
    private Timer? _timer;

    public BinCleanupService(IServiceScopeFactory scopeFactory, ILogger<BinCleanupService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _timer = new Timer(DoCleanup, null, TimeSpan.Zero, TimeSpan.FromHours(1));
        return Task.CompletedTask;
    }

    private void DoCleanup(object? state)
    {
        _ = CleanupAsync();
    }

    private async Task CleanupAsync()
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var fileService = scope.ServiceProvider.GetRequiredService<FileService>();
            await fileService.CleanExpiredBinItemsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Bin cleanup failed");
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var fileService = scope.ServiceProvider.GetRequiredService<FileService>();
            await fileService.RemoveExpiredShareLinksAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Share link cleanup failed");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer?.Change(Timeout.Infinite, 0);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _timer?.Dispose();
    }
}