using DocVersion.Server.Data;
using DocVersion.Server.Models;
using Microsoft.EntityFrameworkCore;

namespace DocVersion.Server.Services;

// The configuration decides until the settings are changed for the first time. After that, the database does.
public class SettingsService(AppDbContext db, IConfiguration config)
{
    private const long BytesPerMegabyte = 1024 * 1024;

    private static readonly SemaphoreSlim ChangeLock = new(1, 1);

    public async Task<AppSettings> GetAsync(CancellationToken cts = default) =>
        await db.AppSettings.AsNoTracking().SingleOrDefaultAsync(cts) ?? FromConfiguration();

    // Saves nothing when the change returns false.
    public async Task<AppSettings?> TryChangeAsync(Func<AppSettings, bool> change)
    {
        await ChangeLock.WaitAsync();
        try
        {
            var settings = await db.AppSettings.SingleOrDefaultAsync();
            var isNew = settings is null;
            settings ??= FromConfiguration();

            if (!change(settings))
            {
                db.ChangeTracker.Clear();
                return null;
            }

            if (isNew)
                db.AppSettings.Add(settings);

            await db.SaveChangesAsync();
            return settings;
        }
        finally
        {
            ChangeLock.Release();
        }
    }

    private AppSettings FromConfiguration() => new()
    {
        Registration = RegistrationMode.Open,
        StorageBytesPerUser = config.GetValue("Storage:MaxMegabytesPerUser", 1024L) * BytesPerMegabyte,
        StorageBytesTotal = config.GetValue("Storage:MaxMegabytesTotal", 5120L) * BytesPerMegabyte
    };
}
