using System.Security.Claims;
using DocVersion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace DocVersion.Server.Security;

// Knows the running requests of every account, live connections included, so that they can be ended before it is removed.
public class AccountSessions
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);

    private readonly Dictionary<HttpContext, string> _running = [];
    private readonly SemaphoreSlim _closeLock = new(1, 1);
    private string? _closedEmail;
    private TaskCompletionSource _allEnded = new();

    public bool TryStart(HttpContext context, string email)
    {
        lock (_running)
            return email != _closedEmail && _running.TryAdd(context, email);
    }

    public void End(HttpContext context)
    {
        lock (_running)
        {
            if (_running.Remove(context, out var email) && email == _closedEmail && !_running.ContainsValue(email))
                _allEnded.TrySetResult();
        }
    }

    // Ends all requests of the account, and lets no new ones in while the action runs.
    public async Task RunClosedAsync(string email, Func<Task> action)
    {
        await _closeLock.WaitAsync();
        try
        {
            lock (_running)
            {
                _closedEmail = email;
                _allEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                var contexts = _running.Where(r => r.Value == email).Select(r => r.Key).ToList();
                if (contexts.Count == 0)
                    _allEnded.SetResult();

                // Inside the lock, because an ended request may give its connection to somebody else.
                foreach (var context in contexts)
                    context.Abort();
            }

            await _allEnded.Task.WaitAsync(MaxWait);
            await action();
        }
        finally
        {
            lock (_running)
                _closedEmail = null;
            _closeLock.Release();
        }
    }
}

public record CurrentAccount(long CreatedAtSeconds);

public static class AccountCheck
{
    // A token stays valid until it expires, so every request also checks that its account still exists.
    public static IApplicationBuilder UseAccountCheck(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.User.FindFirstValue(ClaimTypes.Name) is not { } email)
        {
            await next(context);
            return;
        }

        var sessions = context.RequestServices.GetRequiredService<AccountSessions>();
        var isStarted = sessions.TryStart(context, email);
        try
        {
            // The request is started before the check, so a removal either sees the request or is seen by it.
            var account = isStarted ? await FindAccountAsync(context, email) : null;
            if (account is null)
                context.User = new ClaimsPrincipal(new ClaimsIdentity());
            else
                context.Features.Set(account);

            await next(context);
        }
        finally
        {
            if (isStarted)
                sessions.End(context);
        }
    });

    // Somebody can create a new account with the email of a removed one. Tokens of the old account must not open it.
    public static bool IsTokenFor(this ClaimsPrincipal token, DateTime accountCreatedAt) =>
        long.TryParse(token.FindFirstValue("nbf"), out var issuedAt) && issuedAt >= ToSeconds(accountCreatedAt);

    private static async Task<CurrentAccount?> FindAccountAsync(HttpContext context, string email)
    {
        var createdAt = await context.RequestServices.GetRequiredService<AppDbContext>().UserAccounts
            .Where(u => u.Email == email)
            .Select(u => (DateTime?)u.CreatedAt)
            .SingleOrDefaultAsync();

        return createdAt is { } created && context.User.IsTokenFor(created) ? new CurrentAccount(ToSeconds(created)) : null;
    }

    // SQL Server returns UTC values without a kind.
    private static long ToSeconds(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();
}
