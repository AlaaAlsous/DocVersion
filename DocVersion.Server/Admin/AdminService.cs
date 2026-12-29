using System.Text.Json;
using DocVersion.Server.Data;
using DocVersion.Server.Models;
using DocVersion.Server.Security;
using DocVersion.Server.Services;
using Microsoft.EntityFrameworkCore;

namespace DocVersion.Server.Admin;

public class AdminService(
    AppDbContext db,
    SettingsService settingsService,
    InviteService invites,
    AccountSessions sessions,
    FileStorage storage)
{
    public const string UnsupportedError = "unsupported";
    public const string InvalidError = "invalid_request";

    private const int MaxInvites = 100;

    private static readonly TimeSpan NewAccountPeriod = TimeSpan.FromDays(7);

    public async Task<AdminStatus> GetStatusAsync()
    {
        var newSince = DateTime.UtcNow - NewAccountPeriod;

        return new AdminStatus(ToDto(await settingsService.GetAsync()), new AdminUsage(
            Accounts: await db.UserAccounts.CountAsync(),
            NewAccounts: await db.UserAccounts.CountAsync(u => u.CreatedAt >= newSince),
            StorageBytes: await db.FileHistories.SumAsync(f => f.SizeBytes),
            LargestUserBytes: await db.FileHistories
                .GroupBy(f => f.Username)
                .Select(g => g.Sum(f => f.SizeBytes))
                .OrderByDescending(bytes => bytes)
                .FirstOrDefaultAsync()));
    }

    public async Task<(AdminSettings? Settings, string? Error)> ChangeSettingsAsync(JsonElement changes)
    {
        if (changes.ValueKind != JsonValueKind.Object)
            return (null, InvalidError);

        string? error = null;
        var saved = await settingsService.TryChangeAsync(settings =>
        {
            error = Apply(settings, changes);
            return error is null;
        });
        return saved is null ? (null, error) : (ToDto(saved), null);
    }

    public async Task<IEnumerable<AdminInvite>> GetInvitesAsync() =>
        (await invites.GetLatestAsync(MaxInvites))
            .Select(i => new AdminInvite(i.Id, i.Note, AsUtc(i.CreatedAt), AsUtc(i.ExpiresAt), i.UsedAt is { } usedAt ? AsUtc(usedAt) : null));

    public async Task<AdminInviteCreated?> CreateInviteAsync(JsonElement request)
    {
        if (request.ValueKind != JsonValueKind.Object)
            return null;

        var note = "";
        if (request.TryGetProperty("note", out var value))
        {
            if (value.ValueKind != JsonValueKind.String)
                return null;
            note = value.GetString()!.Trim();
        }

        // PostgreSQL cannot store the null character.
        if (note.Length > Invite.MaxNoteLength || note.Contains('\0'))
            return null;

        var (code, expiresAt) = await invites.CreateAsync(note);
        return new AdminInviteCreated(code, expiresAt);
    }

    public Task DeleteInviteAsync(Guid id) => invites.DeleteAsync(id);

    public async Task<IEnumerable<AdminAccount>> GetAccountsAsync()
    {
        var accounts = await db.UserAccounts
            .OrderByDescending(u => u.CreatedAt)
            .Select(u => new
            {
                u.Id,
                u.Email,
                u.CreatedAt,
                StorageBytes = db.FileHistories.Where(f => f.Username == u.Email).Sum(f => f.SizeBytes)
            })
            .ToListAsync();

        return accounts.Select(a => new AdminAccount(a.Id.ToString(), a.Email, AsUtc(a.CreatedAt), a.StorageBytes));
    }

    public async Task DeleteAccountAsync(long id)
    {
        var email = await db.UserAccounts.Where(u => u.Id == id).Select(u => u.Email).SingleOrDefaultAsync();
        if (email is null)
            return;

        await sessions.RunClosedAsync(email, async () =>
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync(() => DeleteRowsAsync(id, email));

            // The email may belong to a new account by now.
            if (!await db.UserAccounts.AnyAsync(u => u.Email == email))
                await storage.DeleteAllAsync(email);
        });
    }

    private async Task DeleteRowsAsync(long id, string email)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await db.UserAccounts.Where(u => u.Id == id).ExecuteDeleteAsync() == 0)
            return;

        await db.FileHistories.Where(f => f.Username == email).ExecuteDeleteAsync();
        await db.ShareLinks.Where(s => s.Username == email).ExecuteDeleteAsync();
        await db.BinItems.Where(b => b.Username == email).ExecuteDeleteAsync();
        await transaction.CommitAsync();
    }

    private static string? Apply(AppSettings settings, JsonElement changes)
    {
        var changesStorage = false;

        foreach (var change in changes.EnumerateObject())
        {
            var value = change.Value;
            switch (change.Name)
            {
                case "registration":
                    if (value.ValueKind != JsonValueKind.String || !RegistrationMode.IsValid(value.GetString()))
                        return InvalidError;
                    settings.Registration = value.GetString()!;
                    break;

                case "storagePerUserBytes" or "storageTotalBytes":
                    if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var bytes) || bytes <= 0)
                        return InvalidError;
                    changesStorage = true;
                    if (change.Name == "storagePerUserBytes")
                        settings.StorageBytesPerUser = bytes;
                    else
                        settings.StorageBytesTotal = bytes;
                    break;

                default:
                    return UnsupportedError;
            }
        }

        return changesStorage && settings.StorageBytesPerUser > settings.StorageBytesTotal ? InvalidError : null;
    }

    private static AdminSettings ToDto(AppSettings settings) =>
        new(settings.Registration, settings.StorageBytesPerUser, settings.StorageBytesTotal);

    // SQL Server returns UTC values without a kind.
    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
