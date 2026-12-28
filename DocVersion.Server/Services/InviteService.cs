using System.Security.Cryptography;
using System.Text;
using DocVersion.Server.Data;
using DocVersion.Server.Models;
using Microsoft.EntityFrameworkCore;

namespace DocVersion.Server.Services;

public class InviteService(AppDbContext db)
{
    private const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    public Task<List<Invite>> GetLatestAsync(int count) =>
        db.Invites.AsNoTracking().OrderByDescending(i => i.CreatedAt).Take(count).ToListAsync();

    public async Task<(string Code, DateTime ExpiresAt)> CreateAsync(string note)
    {
        var code = string.Join('-', Enumerable.Range(0, 4).Select(_ => RandomNumberGenerator.GetString(Alphabet, 5)));
        var now = DateTime.UtcNow;
        var invite = new Invite
        {
            Id = Guid.CreateVersion7(),
            CodeHash = Hash(code),
            Note = note,
            CreatedAt = now,
            ExpiresAt = now + Lifetime
        };
        db.Invites.Add(invite);
        await db.SaveChangesAsync();
        return (code, invite.ExpiresAt);
    }

    public Task DeleteAsync(Guid id) => db.Invites.Where(i => i.Id == id).ExecuteDeleteAsync();

    public Task<bool> IsUsableAsync(string? code) => Usable(code, DateTime.UtcNow).AnyAsync();

    // Uses the invite and creates the account together. False when the invite is no longer usable.
    public Task<bool> TryAddUserAsync(UserAccount user, string? code) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // The strategy may run this again after a lost connection.
            db.ChangeTracker.Clear();
            user.Id = 0;

            await using var transaction = await db.Database.BeginTransactionAsync();
            var now = DateTime.UtcNow;

            // The check and the use are one statement, so two people cannot use the same code.
            if (await Usable(code, now).ExecuteUpdateAsync(s => s.SetProperty(i => i.UsedAt, now)) != 1)
                return false;

            db.UserAccounts.Add(user);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return true;
        });

    private IQueryable<Invite> Usable(string? code, DateTime now)
    {
        var hash = Hash(code ?? "");
        return db.Invites.Where(i => i.CodeHash == hash && i.UsedAt == null && i.ExpiresAt > now);
    }

    // Dashes, spaces and lower case do not matter when somebody types the code.
    private static byte[] Hash(string code)
    {
        var normalized = new string(code.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
    }
}
